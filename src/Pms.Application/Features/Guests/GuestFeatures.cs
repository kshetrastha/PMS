using System.Text.Json;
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
using Pms.Domain.Auditing;
using Pms.Domain.Common;
using Pms.Domain.Guests;
using D = Pms.Domain.Guests;
using W = Pms.Contracts.Guests;

namespace Pms.Application.Features.Guests;

// Guest profiles (doc 5(a), 8(d)(1)): search, profile, create and update with duplicate warnings.

internal static class GuestRules
{
    /// <summary>Runs a request validator and reports its errors under the request's own field names (no "Data." prefix), as the Web forms expect.</summary>
    public static IRuleBuilderOptionsConditions<T, TData> Flat<T, TData>(this IRuleBuilder<T, TData> rule, IValidator<TData> validator) =>
        rule.CustomAsync(async (data, ctx, ct) =>
        {
            var result = await validator.ValidateAsync(data, ct);
            foreach (var e in result.Errors) ctx.AddFailure(e.PropertyName, e.ErrorMessage);
        });

    public const string PhonePattern = @"^\+?[0-9 ()\-.]{5,32}$";

    public static IRuleBuilderOptions<T, string?> Country<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(c => string.IsNullOrWhiteSpace(c) || Countries.IsValid(c)).WithMessage("Choose a valid country.");

    public static IRuleBuilderOptions<T, string?> Language<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(v => string.IsNullOrWhiteSpace(v) || System.Text.RegularExpressions.Regex.IsMatch(v, Languages.Pattern))
            .WithMessage("Use a language code such as en, ms or zh-CN.");

    /// <summary>The guest, which must exist in the selected property. With <paramref name="forChange"/> it must also be active.</summary>
    public static async Task<Guest> RequireGuestAsync(this IPmsDbContext db, Guid id, bool forChange, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Guests : db.Guests.AsNoTracking();
        var guest = await q.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("Guest", id);
        if (forChange && guest.MergedIntoGuestId is { } survivor)
            throw new ConflictException($"This profile was merged into guest {survivor}. Make changes on that profile.");
        if (forChange && !guest.IsActive) throw new ConflictException("This guest profile is inactive. Reactivate it first.");
        return guest;
    }

    public static async Task<Dictionary<Guid, string>> UserNamesAsync(this IPmsDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }
}

/// <summary>Audit rows that are not a change to a tracked entity: merges and reads of sensitive data.</summary>
internal static class GuestAudit
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static void Add(IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, string entity, Guid id, AuditAction action, object details) =>
        db.AuditLogs.Add(new AuditLog(entity, id.ToString(), action, null, JsonSerializer.Serialize(details, Json),
            user.ActorId, user.ActorType, user.PropertyId, clock.UtcNow, user.CorrelationId, user.IpAddress));
}

internal static class GuestMapping
{
    public static PhoneDto ToDto(this GuestPhone p) => new(p.Type.Map<W.PhoneType>(), p.Number, p.IsPrimary);

    public static GuestDetail ToDetail(this Guest g, string? companyName) => new(
        g.Id, g.Title, g.FirstName, g.LastName, g.Email, g.Phones.OrderByDescending(p => p.IsPrimary).Select(p => p.ToDto()).ToList(),
        g.NoContactDetails, g.AddressLine1, g.AddressLine2, g.City, g.State, g.Postcode, g.CountryCode, g.NationalityCode, g.DateOfBirth,
        g.LanguageCode, g.VipLevel, g.CompanyId, companyName, g.MarketingConsent, g.MarketingConsentAtUtc, g.MarketingConsentSource,
        g.LoyaltyTier.Map<W.LoyaltyTier>(), g.LoyaltyNumber, g.LoyaltyPoints, g.IsActive, g.MergedIntoGuestId, g.MergedAtUtc,
        g.CreatedAtUtc, g.Version);
}

// ---------- List ----------

public sealed record GetGuestsQuery : PagedQuery, IRequest<PagedResponse<GuestListItem>>, IRequirePermission
{
    public Guid? CompanyId { get; init; }
    public int? VipLevel { get; init; }
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Guests.Read;

    public static readonly SortMap<Guest> Sorts = new("lastName",
        SortMap<Guest>.Key("lastName", g => g.LastName).Then(g => g.FirstName),
        SortMap<Guest>.Key("firstName", g => g.FirstName).Then(g => g.LastName),
        SortMap<Guest>.Key("createdAt", g => g.CreatedAtUtc),
        SortMap<Guest>.Key("vipLevel", g => g.VipLevel));
}

internal sealed record GuestRow(
    Guid Id, string? Title, string FirstName, string LastName, string? Email, string? PrimaryPhone, string? NationalityCode,
    string? CompanyName, int VipLevel, D.LoyaltyTier LoyaltyTier, bool IsActive, Guid? MergedIntoGuestId)
{
    public GuestListItem ToItem() => new(Id, Title, FirstName, LastName, Email, PrimaryPhone, NationalityCode, CompanyName, VipLevel,
        LoyaltyTier.Map<W.LoyaltyTier>(), IsActive, MergedIntoGuestId);
}

internal sealed class GetGuestsQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetGuestsQuery, PagedResponse<GuestListItem>>
{
    public async Task<PagedResponse<GuestListItem>> Handle(GetGuestsQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.Guests.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(g => g.IsActive == active);
        if (request.CompanyId is { } company) q = q.Where(g => g.CompanyId == company);
        if (request.VipLevel is { } vip) q = q.Where(g => g.VipLevel >= vip);

        if (request.Term is { } term)
        {
            var name = GuestMatching.NameKey(term);
            var email = term.ToLowerInvariant();
            var digits = new string(term.Where(char.IsAsciiDigit).ToArray());
            var phone = digits.Length > GuestMatching.PhoneDigits ? digits[^GuestMatching.PhoneDigits..] : digits;
            var byPhone = phone.Length >= 4;
            // LIKE, not Contains: the trigram indexes (Phase 10, P2) serve LIKE '%…%'.
            var nameLike = SearchPatterns.Contains(name);
            var emailLike = SearchPatterns.Contains(email);
            var phoneLike = SearchPatterns.Contains(phone);
            q = q.Where(g =>
                (name != "" && (EF.Functions.Like(g.FirstNameKey, nameLike) || EF.Functions.Like(g.LastNameKey, nameLike)
                                || EF.Functions.Like(g.FirstNameKey + " " + g.LastNameKey, nameLike) || EF.Functions.Like(g.LastNameKey + " " + g.FirstNameKey, nameLike)))
                || (g.Email != null && EF.Functions.Like(g.Email, emailLike))
                || (byPhone && g.Phones.Any(p => EF.Functions.Like(p.NumberKey, phoneLike))));
        }

        var page = await GetGuestsQuery.Sorts.Apply(q, request)
            .Select(g => new GuestRow(g.Id, g.Title, g.FirstName, g.LastName, g.Email,
                g.Phones.Where(p => p.IsPrimary).Select(p => p.Number).FirstOrDefault(), g.NationalityCode,
                db.CompanyProfiles.Where(c => c.Id == g.CompanyId).Select(c => c.Name).FirstOrDefault(),
                g.VipLevel, g.LoyaltyTier, g.IsActive, g.MergedIntoGuestId))
            .ToPagedResultAsync(request, cancellationToken);
        return page.Map(r => r.ToItem());
    }
}

/// <summary>Guests holding a document with this exact number (matched by its hash, any type or country). At most 20.</summary>
public sealed record FindGuestsByDocumentQuery(string Number) : IRequest<IReadOnlyList<GuestListItem>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class FindGuestsByDocumentQueryValidator : AbstractValidator<FindGuestsByDocumentQuery>
{
    public FindGuestsByDocumentQueryValidator() =>
        RuleFor(x => x.Number).NotEmpty().Must(n => GuestMatching.DocumentNumberKey(n).Length is >= 4 and <= 32)
            .WithMessage("A document number has 4–32 letters or digits.");
}

internal sealed class FindGuestsByDocumentQueryHandler(IPmsDbContext db, ICurrentUser currentUser, ISensitiveDataProtector protector)
    : IRequestHandler<FindGuestsByDocumentQuery, IReadOnlyList<GuestListItem>>
{
    public async Task<IReadOnlyList<GuestListItem>> Handle(FindGuestsByDocumentQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var hash = protector.Hash(GuestMatching.DocumentNumberKey(request.Number));
        var rows = await db.Guests.AsNoTracking()
            .Where(g => db.GuestIdentityDocuments.Any(d => d.GuestId == g.Id && d.IsActive && d.NumberHash == hash))
            .OrderBy(g => g.LastName).ThenBy(g => g.FirstName)
            .Select(g => new GuestRow(g.Id, g.Title, g.FirstName, g.LastName, g.Email,
                g.Phones.Where(p => p.IsPrimary).Select(p => p.Number).FirstOrDefault(), g.NationalityCode,
                db.CompanyProfiles.Where(c => c.Id == g.CompanyId).Select(c => c.Name).FirstOrDefault(),
                g.VipLevel, g.LoyaltyTier, g.IsActive, g.MergedIntoGuestId))
            .Take(20)
            .ToListAsync(cancellationToken);
        return rows.Select(r => r.ToItem()).ToList();
    }
}

// ---------- Detail ----------

/// <summary>A merged profile still resolves (old links keep working); the result names the survivor.</summary>
public sealed record GetGuestQuery(Guid Id) : IRequest<GuestDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetGuestQueryHandler(IPmsDbContext db) : IRequestHandler<GetGuestQuery, GuestDetail>
{
    public async Task<GuestDetail> Handle(GetGuestQuery request, CancellationToken cancellationToken)
    {
        var g = await db.RequireGuestAsync(request.Id, forChange: false, cancellationToken);
        var company = g.CompanyId is { } cid
            ? await db.CompanyProfiles.AsNoTracking().Where(c => c.Id == cid).Select(c => c.Name).SingleOrDefaultAsync(cancellationToken)
            : null;
        return g.ToDetail(company);
    }
}

// ---------- Create / update ----------

public sealed record SaveGuestCommand(Guid? Id, GuestRequest Data) : IRequest<GuestSaveResult>, IRequirePermission
{
    public string RequiredPermission => Id is null ? Permissions.Guests.Create : Permissions.Guests.Update;
}

internal sealed class GuestRequestValidator : AbstractValidator<GuestRequest>
{
    public GuestRequestValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Title).MaximumLength(16);
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phones).Must(p => p.Count <= 5).WithMessage("A guest can have at most 5 phone numbers.");
        RuleForEach(x => x.Phones).ChildRules(p =>
        {
            p.RuleFor(x => x.Number).NotEmpty().Matches(GuestRules.PhonePattern).WithMessage("Enter a phone number (digits, spaces, + ( ) - .).");
            p.RuleFor(x => x.Type).IsInEnum();
        });
        RuleFor(x => x.Email)
            .Must((x, email) => !string.IsNullOrWhiteSpace(email) || x.Phones.Any(p => !string.IsNullOrWhiteSpace(p.Number)) || x.NoContactDetails)
            .WithMessage("Give an email or a phone number, or tick \"No contact details\".");
        RuleFor(x => x.AddressLine1).MaximumLength(200);
        RuleFor(x => x.AddressLine2).MaximumLength(200);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.State).MaximumLength(100);
        RuleFor(x => x.Postcode).MaximumLength(20);
        RuleFor(x => x.CountryCode).Country();
        RuleFor(x => x.NationalityCode).Country();
        RuleFor(x => x.LanguageCode).Language();
        RuleFor(x => x.VipLevel).InclusiveBetween(0, Guest.MaxVipLevel);
        RuleFor(x => x.MarketingConsentSource).MaximumLength(100);
        RuleFor(x => x.CompanyId)
            .MustAsync(async (id, ct) => await db.CompanyProfiles.AnyAsync(c => c.Id == id && c.IsActive, ct))
            .When(x => x.CompanyId is not null).WithMessage("Choose an active company or travel agent.");
    }
}

internal sealed class SaveGuestCommandValidator : AbstractValidator<SaveGuestCommand>
{
    public SaveGuestCommandValidator(IPmsDbContext db) => RuleFor(x => x.Data).Flat(new GuestRequestValidator(db));
}

internal sealed class SaveGuestCommandHandler(
    IPmsDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IBusinessDateProvider businessDate)
    : IRequestHandler<SaveGuestCommand, GuestSaveResult>
{
    public async Task<GuestSaveResult> Handle(SaveGuestCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        Guest guest;
        if (request.Id is { } id)
        {
            guest = await db.Guests.SingleOrDefaultAsync(g => g.Id == id, cancellationToken) ?? throw new NotFoundException("Guest", id);
            if (guest.MergedIntoGuestId is not null) throw new ConflictException("This profile was merged and can no longer be changed.");
            if (guest.Version != d.Version) throw new ConflictException("This guest was changed by someone else. Reload and try again.");
        }
        else
        {
            guest = new Guest(propertyId, d.FirstName, d.LastName);
            db.Guests.Add(guest);
        }

        var today = await businessDate.GetBusinessDateAsync(propertyId, cancellationToken);
        guest.SetName(d.Title, d.FirstName, d.LastName);
        guest.SetContact(d.Email, d.Phones.Select(p => (p.Type.Map<D.PhoneType>(), p.Number, p.IsPrimary)), d.NoContactDetails);
        guest.SetAddress(d.AddressLine1, d.AddressLine2, d.City, d.State, d.Postcode, d.CountryCode);
        guest.SetPersonal(d.NationalityCode, d.DateOfBirth, d.LanguageCode, today);
        guest.SetVip(d.VipLevel);
        guest.SetCompany(d.CompanyId);
        guest.SetMarketingConsent(d.MarketingConsent, d.MarketingConsentSource, clock.UtcNow);
        guest.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);

        var duplicates = guest.IsActive
            ? await DuplicateCandidates.ForAsync(db, guest.Id, await DuplicateCandidates.FactsAsync(db, guest, cancellationToken), cancellationToken)
            : [];
        return new GuestSaveResult(guest.Id, duplicates);
    }
}

/// <summary>Checks a guest form for likely duplicates before it is saved (the UI shows them; saving is never blocked).</summary>
public sealed record CheckGuestDuplicatesQuery(Guid? Id, GuestRequest Data) : IRequest<IReadOnlyList<PossibleDuplicate>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class CheckGuestDuplicatesQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<CheckGuestDuplicatesQuery, IReadOnlyList<PossibleDuplicate>>
{
    public async Task<IReadOnlyList<PossibleDuplicate>> Handle(CheckGuestDuplicatesQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var d = request.Data;
        var hashes = request.Id is { } id
            ? await db.GuestIdentityDocuments.AsNoTracking().Where(x => x.GuestId == id && x.IsActive).Select(x => x.NumberHash).ToListAsync(cancellationToken)
            : [];
        var facts = GuestMatchFacts.From(d.FirstName, d.LastName, d.DateOfBirth, d.Email, d.Phones.Select(p => p.Number), hashes);
        return await DuplicateCandidates.ForAsync(db, request.Id, facts, cancellationToken);
    }
}

/// <summary>Scores one guest against candidates found through the indexed matching keys (in memory, at most 200 candidates).</summary>
internal static class DuplicateCandidates
{
    public static async Task<GuestMatchFacts> FactsAsync(IPmsDbContext db, Guest guest, CancellationToken ct)
    {
        var hashes = await db.GuestIdentityDocuments.AsNoTracking().Where(x => x.GuestId == guest.Id && x.IsActive)
            .Select(x => x.NumberHash).ToListAsync(ct);
        return new GuestMatchFacts(guest.FirstNameKey, guest.LastNameKey, guest.DateOfBirth, guest.EmailKey,
            guest.Phones.Select(p => p.NumberKey).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal), hashes.ToHashSet(StringComparer.Ordinal));
    }

    public static async Task<IReadOnlyList<PossibleDuplicate>> ForAsync(IPmsDbContext db, Guid? selfId, GuestMatchFacts facts, CancellationToken ct)
    {
        var phones = facts.PhoneKeys.ToList();
        var hashes = facts.DocumentHashes.ToList();
        var email = facts.EmailKey;
        var first = facts.FirstNameKey;
        var last = facts.LastNameKey;
        if (email.Length == 0 && phones.Count == 0 && hashes.Count == 0 && last.Length == 0) return [];

        var candidates = await db.Guests.AsNoTracking()
            .Where(g => g.IsActive && (selfId == null || g.Id != selfId.Value))
            .Where(g => (email != "" && g.EmailKey == email)
                        || (last != "" && (g.LastNameKey == last || (first != "" && g.LastNameKey == first && g.FirstNameKey == last)))
                        || g.Phones.Any(p => phones.Contains(p.NumberKey))
                        || db.GuestIdentityDocuments.Any(x => x.GuestId == g.Id && x.IsActive && hashes.Contains(x.NumberHash)))
            .Select(g => new
            {
                g.Id, g.FirstName, g.LastName, g.FirstNameKey, g.LastNameKey, g.DateOfBirth, g.Email, g.EmailKey,
                PhoneKeys = g.Phones.Select(p => p.NumberKey).ToList(),
                Phone = g.Phones.Where(p => p.IsPrimary).Select(p => p.Number).FirstOrDefault(),
                Hashes = db.GuestIdentityDocuments.Where(x => x.GuestId == g.Id && x.IsActive).Select(x => x.NumberHash).ToList(),
            })
            .Take(200)
            .ToListAsync(ct);

        var dismissed = selfId is { } self
            ? (await db.GuestDuplicateDismissals.AsNoTracking().Where(x => x.GuestAId == self || x.GuestBId == self)
                .Select(x => x.GuestAId == self ? x.GuestBId : x.GuestAId).ToListAsync(ct)).ToHashSet()
            : [];

        return candidates
            .Where(c => !dismissed.Contains(c.Id))
            .Select(c => (c, score: GuestMatching.Score(facts, new GuestMatchFacts(c.FirstNameKey, c.LastNameKey, c.DateOfBirth, c.EmailKey,
                c.PhoneKeys.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal), c.Hashes.ToHashSet(StringComparer.Ordinal)))))
            .Where(x => x.score.Score >= GuestMatching.PossibleThreshold)
            .OrderByDescending(x => x.score.Score).ThenBy(x => x.c.LastName)
            .Take(10)
            .Select(x => new PossibleDuplicate(x.c.Id, $"{x.c.FirstName} {x.c.LastName}", x.c.Email, x.c.Phone, x.c.DateOfBirth, x.score.Score,
                x.score.Band.Map<W.DuplicateBand>(), x.score.Rules.Select(r => r.Map<W.DuplicateRule>()).ToList()))
            .ToList();
    }
}
