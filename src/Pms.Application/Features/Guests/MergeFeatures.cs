using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Guests;
using D = Pms.Domain.Guests;
using W = Pms.Contracts.Guests;

namespace Pms.Application.Features.Guests;

// Duplicate detection and merge (doc 5(e)). Needs guests.merge.

// ---------- Queue ----------

public sealed record GetDuplicatePairsQuery : PagedQuery, IRequest<PagedResponse<DuplicatePairItem>>, IRequirePermission
{
    public int? MinScore { get; init; }
    public string RequiredPermission => Permissions.Guests.Merge;
}

internal sealed class GetDuplicatePairsQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IGuestDuplicateFinder finder)
    : IRequestHandler<GetDuplicatePairsQuery, PagedResponse<DuplicatePairItem>>
{
    public async Task<PagedResponse<DuplicatePairItem>> Handle(GetDuplicatePairsQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var min = Math.Clamp(request.MinScore ?? GuestMatching.PossibleThreshold, GuestMatching.PossibleThreshold, 100);
        var page = await finder.FindAsync(propertyId, min, request.EffectivePage, request.EffectivePageSize, cancellationToken);
        var ids = page.Items.SelectMany(p => new[] { p.GuestAId, p.GuestBId }).Distinct().ToList();
        var summaries = await GuestSummaries.LoadAsync(db, ids, cancellationToken);
        return page.Map(p => new DuplicatePairItem(summaries[p.GuestAId], summaries[p.GuestBId], p.Score,
            GuestMatching.Band(p.Score).Map<W.DuplicateBand>(),
            p.Rules.Select(r => Enum.Parse<W.DuplicateRule>(r)).OrderBy(r => r).ToList()));
    }
}

internal static class GuestSummaries
{
    public static async Task<Dictionary<Guid, GuestSummary>> LoadAsync(IPmsDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        return await db.Guests.AsNoTracking().Where(g => ids.Contains(g.Id))
            .Select(g => new GuestSummary(g.Id, g.FirstName + " " + g.LastName, g.Email,
                g.Phones.Where(p => p.IsPrimary).Select(p => p.Number).FirstOrDefault(), g.DateOfBirth, g.NationalityCode,
                db.GuestIdentityDocuments.Count(d => d.GuestId == g.Id && d.IsActive), g.CreatedAtUtc))
            .ToDictionaryAsync(s => s.Id, ct);
    }
}

public sealed record DismissDuplicateCommand(Guid GuestAId, Guid GuestBId) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Merge;
}

internal sealed class DismissDuplicateCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<DismissDuplicateCommand>
{
    public async Task Handle(DismissDuplicateCommand request, CancellationToken cancellationToken)
    {
        if (request.GuestAId == request.GuestBId) throw new ConflictException("Choose two different guests.");
        await db.RequireGuestAsync(request.GuestAId, forChange: false, cancellationToken);
        await db.RequireGuestAsync(request.GuestBId, forChange: false, cancellationToken);
        var (a, b) = GuestDuplicateDismissal.Order(request.GuestAId, request.GuestBId);
        if (await db.GuestDuplicateDismissals.AnyAsync(x => x.GuestAId == a && x.GuestBId == b, cancellationToken)) return;
        db.GuestDuplicateDismissals.Add(new GuestDuplicateDismissal(currentUser.RequireProperty(), a, b));
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---------- Merge ----------

public sealed record MergeGuestsCommand(Guid SurvivorId, MergeGuestsRequest Data) : IRequest<MergeGuestsResult>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Merge;
}

internal sealed class MergeGuestsCommandValidator : AbstractValidator<MergeGuestsCommand>
{
    public MergeGuestsCommandValidator()
    {
        RuleFor(x => x.Data.MergedGuestId).NotEmpty().NotEqual(x => x.SurvivorId)
            .WithMessage("Choose a different guest to merge.").OverridePropertyName(nameof(MergeGuestsRequest.MergedGuestId));
        RuleForEach(x => x.Data.TakeFromMerged).IsInEnum().OverridePropertyName(nameof(MergeGuestsRequest.TakeFromMerged));
    }
}

/// <summary>
/// One transaction, entirely through EF so the audit interceptor records every moved row:
/// chosen fields are copied to the survivor; documents, preferences, communication entries and loyalty notes are re-pointed;
/// phones the survivor lacks are added; loyalty keeps the higher tier and adds the points; later modules move their rows
/// through <see cref="IGuestMergeParticipant"/>. The merged profile stays, inactive, with MergedIntoGuestId.
/// A summary row with action Merge records who merged what.
/// </summary>
internal sealed class MergeGuestsCommandHandler(
    IPmsDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IBusinessDateProvider businessDate,
    IEnumerable<IGuestMergeParticipant> participants)
    : IRequestHandler<MergeGuestsCommand, MergeGuestsResult>
{
    public async Task<MergeGuestsResult> Handle(MergeGuestsCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var survivor = await db.RequireGuestAsync(request.SurvivorId, forChange: true, cancellationToken, track: true);
        var merged = await db.RequireGuestAsync(request.Data.MergedGuestId, forChange: true, cancellationToken, track: true);
        if (survivor.Version != request.Data.SurvivorVersion || merged.Version != request.Data.MergedVersion)
            throw new ConflictException("One of the profiles was changed by someone else. Reload and try again.");

        var now = clock.UtcNow;
        var take = request.Data.TakeFromMerged.ToHashSet();
        var today = await businessDate.GetBusinessDateAsync(propertyId, cancellationToken);
        var phonesAdded = survivor.AbsorbPhones(merged.Phones);
        ApplyFields(survivor, merged, take, today, now);

        survivor.SetLoyalty(
            (D.LoyaltyTier)Math.Max((int)survivor.LoyaltyTier, (int)merged.LoyaltyTier),
            survivor.LoyaltyNumber ?? merged.LoyaltyNumber,
            checked(survivor.LoyaltyPoints + merged.LoyaltyPoints));

        // Identity documents: move all; a document the survivor already has is moved but retired (kept for history).
        var survivorHashes = await db.GuestIdentityDocuments.Where(d => d.GuestId == survivor.Id && d.IsActive)
            .Select(d => d.NumberHash).ToListAsync(cancellationToken);
        var docs = await db.GuestIdentityDocuments.Where(d => d.GuestId == merged.Id).ToListAsync(cancellationToken);
        foreach (var doc in docs)
        {
            doc.MoveTo(survivor.Id);
            if (doc.IsActive && survivorHashes.Contains(doc.NumberHash)) doc.SetActive(false);
        }

        var survivorPrefs = await db.GuestPreferences.Where(p => p.GuestId == survivor.Id && p.IsActive).ToListAsync(cancellationToken);
        var prefs = await db.GuestPreferences.Where(p => p.GuestId == merged.Id).ToListAsync(cancellationToken);
        foreach (var pref in prefs)
        {
            pref.MoveTo(survivor.Id);
            if (pref.IsActive && survivorPrefs.Any(s => s.SameAs(pref.Category, pref.Value))) pref.SetActive(false);
        }

        var comms = await db.CommunicationLogEntries.Where(c => c.GuestId == merged.Id).ToListAsync(cancellationToken);
        foreach (var c in comms) c.MoveTo(survivor.Id);

        var notes = await db.LoyaltyNotes.Where(n => n.GuestId == merged.Id).ToListAsync(cancellationToken);
        foreach (var n in notes) n.MoveTo(survivor.Id);

        var other = 0;
        foreach (var participant in participants)
            other += await participant.MoveAsync(merged.Id, survivor.Id, cancellationToken);

        merged.MarkMergedInto(survivor.Id, currentUser.ActorId, now);

        GuestAudit.Add(db, currentUser, clock, nameof(Guest), survivor.Id, Domain.Common.AuditAction.Merge, new
        {
            SurvivorId = survivor.Id,
            MergedGuestId = merged.Id,
            TakenFromMerged = take.OrderBy(f => f).ToList(),
            DocumentsMoved = docs.Count,
            PreferencesMoved = prefs.Count,
            CommunicationsMoved = comms.Count,
            LoyaltyNotesMoved = notes.Count,
            PhonesAdded = phonesAdded,
            OtherRecordsMoved = other,
        });

        await db.SaveChangesAsync(cancellationToken);
        return new MergeGuestsResult(survivor.Id, merged.Id, docs.Count, prefs.Count, comms.Count, notes.Count, phonesAdded, other);
    }

    private static void ApplyFields(Guest s, Guest m, HashSet<MergeField> take, DateOnly today, DateTime now)
    {
        if (take.Contains(MergeField.Name)) s.SetName(m.Title, m.FirstName, m.LastName);

        var phones = s.Phones.Select(p => (p.Type, p.Number, p.IsPrimary)).ToList();
        var email = take.Contains(MergeField.Email) ? m.Email : s.Email;
        // Phones were absorbed already, so contact details from the merged profile lift the "no contact" flag.
        s.SetContact(email, phones, s.NoContactDetails && email is null && phones.Count == 0);

        if (take.Contains(MergeField.Address)) s.SetAddress(m.AddressLine1, m.AddressLine2, m.City, m.State, m.Postcode, m.CountryCode);
        s.SetPersonal(
            take.Contains(MergeField.Nationality) ? m.NationalityCode : s.NationalityCode,
            take.Contains(MergeField.DateOfBirth) ? m.DateOfBirth : s.DateOfBirth,
            take.Contains(MergeField.Language) ? m.LanguageCode : s.LanguageCode,
            today);
        if (take.Contains(MergeField.VipLevel)) s.SetVip(m.VipLevel);
        if (take.Contains(MergeField.Company)) s.SetCompany(m.CompanyId);
        if (take.Contains(MergeField.MarketingConsent)) s.SetMarketingConsent(m.MarketingConsent, m.MarketingConsentSource, m.MarketingConsentAtUtc ?? now);
    }
}
