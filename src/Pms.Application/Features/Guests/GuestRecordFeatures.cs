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
using Pms.Domain.Guests;
using D = Pms.Domain.Guests;
using W = Pms.Contracts.Guests;

namespace Pms.Application.Features.Guests;

// Preferences (5(c)), communication log (8(d)(3)), loyalty (5(d)) and stay history (5(b)).

// ---------- Preferences ----------

public sealed record GetPreferencesQuery(Guid GuestId, bool IncludeInactive = false) : IRequest<IReadOnlyList<PreferenceItem>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed record PreferenceRow(Guid Id, D.PreferenceCategory Category, string Value, bool IsActive, DateTime CreatedAtUtc);

internal sealed class GetPreferencesQueryHandler(IPmsDbContext db) : IRequestHandler<GetPreferencesQuery, IReadOnlyList<PreferenceItem>>
{
    public async Task<IReadOnlyList<PreferenceItem>> Handle(GetPreferencesQuery request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: false, cancellationToken);
        var rows = await db.GuestPreferences.AsNoTracking()
            .Where(p => p.GuestId == request.GuestId && (request.IncludeInactive || p.IsActive))
            .OrderByDescending(p => p.IsActive).ThenBy(p => p.CreatedAtUtc)
            .Select(p => new PreferenceRow(p.Id, p.Category, p.Value, p.IsActive, p.CreatedAtUtc))
            .ToListAsync(cancellationToken);
        return rows.OrderBy(r => r.Category).Select(r => new PreferenceItem(r.Id, r.Category.Map<W.PreferenceCategory>(), r.Value, r.IsActive, r.CreatedAtUtc)).ToList();
    }
}

public sealed record AddPreferenceCommand(Guid GuestId, PreferenceRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class AddPreferenceCommandValidator : AbstractValidator<AddPreferenceCommand>
{
    public AddPreferenceCommandValidator()
    {
        RuleFor(x => x.Data.Category).IsInEnum().OverridePropertyName(nameof(PreferenceRequest.Category));
        RuleFor(x => x.Data.Value).NotEmpty().MaximumLength(GuestPreference.MaxValueLength).OverridePropertyName(nameof(PreferenceRequest.Value));
    }
}

internal sealed class AddPreferenceCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<AddPreferenceCommand, Guid>
{
    public async Task<Guid> Handle(AddPreferenceCommand request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        var category = request.Data.Category.Map<D.PreferenceCategory>();
        var existing = await db.GuestPreferences.Where(p => p.GuestId == request.GuestId && p.IsActive && p.Category == category).ToListAsync(cancellationToken);
        if (existing.Any(p => p.SameAs(category, request.Data.Value))) throw new ConflictException("The guest already has this preference.");
        var pref = new GuestPreference(currentUser.RequireProperty(), request.GuestId, category, request.Data.Value);
        db.GuestPreferences.Add(pref);
        await db.SaveChangesAsync(cancellationToken);
        return pref.Id;
    }
}

public sealed record DeactivatePreferenceCommand(Guid GuestId, Guid PreferenceId) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class DeactivatePreferenceCommandHandler(IPmsDbContext db) : IRequestHandler<DeactivatePreferenceCommand>
{
    public async Task Handle(DeactivatePreferenceCommand request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        var pref = await db.GuestPreferences.SingleOrDefaultAsync(p => p.Id == request.PreferenceId && p.GuestId == request.GuestId, cancellationToken)
                   ?? throw new NotFoundException("Preference", request.PreferenceId);
        pref.SetActive(false);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---------- Communication log ----------

public sealed record GetCommunicationsQuery : PagedQuery, IRequest<PagedResponse<CommunicationItem>>, IRequirePermission
{
    public Guid GuestId { get; init; }
    public string RequiredPermission => Permissions.Guests.Read;

    public static readonly SortMap<CommunicationLogEntry> Sorts = new("occurredAt",
        SortMap<CommunicationLogEntry>.Key("occurredAt", c => c.OccurredAtUtc));
}

internal sealed record CommunicationRow(
    Guid Id, D.CommunicationChannel Channel, D.CommunicationDirection Direction, string Subject, string? Body, DateTime OccurredAtUtc, string? LoggedBy);

internal sealed class GetCommunicationsQueryHandler(IPmsDbContext db) : IRequestHandler<GetCommunicationsQuery, PagedResponse<CommunicationItem>>
{
    public async Task<PagedResponse<CommunicationItem>> Handle(GetCommunicationsQuery request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: false, cancellationToken);
        var q = db.CommunicationLogEntries.AsNoTracking().Where(c => c.GuestId == request.GuestId);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            q = q.Where(c => c.Subject.ToLower().Contains(t) || (c.Body != null && c.Body.ToLower().Contains(t)));
        }
        // Newest first unless the caller asks otherwise.
        var paging = string.IsNullOrWhiteSpace(request.SortDir) ? request with { SortDir = "desc" } : request;
        var page = await GetCommunicationsQuery.Sorts.Apply(q, paging)
            .Select(c => new CommunicationRow(c.Id, c.Channel, c.Direction, c.Subject, c.Body, c.OccurredAtUtc,
                db.Users.Where(u => u.Id == c.LoggedBy).Select(u => u.DisplayName).FirstOrDefault()))
            .ToPagedResultAsync(paging, cancellationToken);
        return page.Map(r => new CommunicationItem(r.Id, r.Channel.Map<W.CommunicationChannel>(), r.Direction.Map<W.CommunicationDirection>(),
            r.Subject, r.Body, r.OccurredAtUtc, r.LoggedBy));
    }
}

public sealed record AddCommunicationCommand(Guid GuestId, CommunicationRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class AddCommunicationCommandValidator : AbstractValidator<AddCommunicationCommand>
{
    public AddCommunicationCommandValidator()
    {
        RuleFor(x => x.Data.Channel).IsInEnum().OverridePropertyName(nameof(CommunicationRequest.Channel));
        RuleFor(x => x.Data.Direction).IsInEnum().OverridePropertyName(nameof(CommunicationRequest.Direction));
        RuleFor(x => x.Data.Subject).NotEmpty().MaximumLength(CommunicationLogEntry.MaxSubjectLength).OverridePropertyName(nameof(CommunicationRequest.Subject));
        RuleFor(x => x.Data.Body).MaximumLength(CommunicationLogEntry.MaxBodyLength).OverridePropertyName(nameof(CommunicationRequest.Body));
    }
}

internal sealed class AddCommunicationCommandHandler(IPmsDbContext db, ICurrentUser currentUser, IDateTimeProvider clock)
    : IRequestHandler<AddCommunicationCommand, Guid>
{
    public async Task<Guid> Handle(AddCommunicationCommand request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        var d = request.Data;
        var entry = new CommunicationLogEntry(currentUser.RequireProperty(), request.GuestId, d.Channel.Map<D.CommunicationChannel>(),
            d.Direction.Map<D.CommunicationDirection>(), d.Subject, d.Body, clock.UtcNow, currentUser.ActorId);
        db.CommunicationLogEntries.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        return entry.Id;
    }
}

// ---------- Loyalty ----------

public sealed record UpdateLoyaltyCommand(Guid GuestId, LoyaltyRequest Data) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class UpdateLoyaltyCommandValidator : AbstractValidator<UpdateLoyaltyCommand>
{
    public UpdateLoyaltyCommandValidator()
    {
        RuleFor(x => x.Data.Tier).IsInEnum().OverridePropertyName(nameof(LoyaltyRequest.Tier));
        RuleFor(x => x.Data.Number).MaximumLength(32).OverridePropertyName(nameof(LoyaltyRequest.Number));
        RuleFor(x => x.Data.Points).InclusiveBetween(0, 100_000_000).OverridePropertyName(nameof(LoyaltyRequest.Points));
    }
}

internal sealed class UpdateLoyaltyCommandHandler(IPmsDbContext db) : IRequestHandler<UpdateLoyaltyCommand>
{
    public async Task Handle(UpdateLoyaltyCommand request, CancellationToken cancellationToken)
    {
        var guest = await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken, track: true);
        if (guest.Version != request.Data.Version) throw new ConflictException("This guest was changed by someone else. Reload and try again.");
        guest.SetLoyalty(request.Data.Tier.Map<D.LoyaltyTier>(), request.Data.Number, request.Data.Points);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed record GetLoyaltyNotesQuery(Guid GuestId, bool IncludeInactive = false) : IRequest<IReadOnlyList<LoyaltyNoteItem>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetLoyaltyNotesQueryHandler(IPmsDbContext db) : IRequestHandler<GetLoyaltyNotesQuery, IReadOnlyList<LoyaltyNoteItem>>
{
    public async Task<IReadOnlyList<LoyaltyNoteItem>> Handle(GetLoyaltyNotesQuery request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: false, cancellationToken);
        return await db.LoyaltyNotes.AsNoTracking()
            .Where(n => n.GuestId == request.GuestId && (request.IncludeInactive || n.IsActive))
            .OrderByDescending(n => n.CreatedAtUtc)
            .Select(n => new LoyaltyNoteItem(n.Id, n.Text, n.CreatedAtUtc,
                db.Users.Where(u => u.Id == n.CreatedBy).Select(u => u.DisplayName).FirstOrDefault(), n.IsActive))
            .ToListAsync(cancellationToken);
    }
}

public sealed record AddLoyaltyNoteCommand(Guid GuestId, LoyaltyNoteRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class AddLoyaltyNoteCommandValidator : AbstractValidator<AddLoyaltyNoteCommand>
{
    public AddLoyaltyNoteCommandValidator() =>
        RuleFor(x => x.Data.Text).NotEmpty().MaximumLength(LoyaltyNote.MaxTextLength).OverridePropertyName(nameof(LoyaltyNoteRequest.Text));
}

internal sealed class AddLoyaltyNoteCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<AddLoyaltyNoteCommand, Guid>
{
    public async Task<Guid> Handle(AddLoyaltyNoteCommand request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        var note = new LoyaltyNote(currentUser.RequireProperty(), request.GuestId, request.Data.Text);
        db.LoyaltyNotes.Add(note);
        await db.SaveChangesAsync(cancellationToken);
        return note.Id;
    }
}

public sealed record DeactivateLoyaltyNoteCommand(Guid GuestId, Guid NoteId) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class DeactivateLoyaltyNoteCommandHandler(IPmsDbContext db) : IRequestHandler<DeactivateLoyaltyNoteCommand>
{
    public async Task Handle(DeactivateLoyaltyNoteCommand request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        var note = await db.LoyaltyNotes.SingleOrDefaultAsync(n => n.Id == request.NoteId && n.GuestId == request.GuestId, cancellationToken)
                   ?? throw new NotFoundException("Loyalty note", request.NoteId);
        note.SetActive(false);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---------- Stay history ----------

public sealed record GetGuestStaysQuery : PagedQuery, IRequest<PagedResponse<GuestStayItem>>, IRequirePermission
{
    public Guid GuestId { get; init; }
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetGuestStaysQueryHandler(IPmsDbContext db, IGuestStayHistoryProvider stays) : IRequestHandler<GetGuestStaysQuery, PagedResponse<GuestStayItem>>
{
    public async Task<PagedResponse<GuestStayItem>> Handle(GetGuestStaysQuery request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: false, cancellationToken);
        return await stays.GetStaysAsync(request.GuestId, request.EffectivePage, request.EffectivePageSize, cancellationToken);
    }
}
