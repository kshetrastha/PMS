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
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using D = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reservations;

// ================================================================ Holds (doc 2(c), 8(f)(1))

public sealed record GetHoldsQuery : PagedQuery, IRequest<PagedResponse<HoldListItem>>, IRequirePermission
{
    public HoldStatus? Status { get; init; }
    public Guid? RoomTypeId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public string RequiredPermission => Permissions.Reservations.Read;

    public static readonly SortMap<D.InventoryHold> Sorts = new("expires",
        SortMap<D.InventoryHold>.Key("expires", h => h.ExpiresAtUtc).Then(h => h.Id),
        SortMap<D.InventoryHold>.Key("arrival", h => h.Arrival).Then(h => h.Id),
        SortMap<D.InventoryHold>.Key("created", h => h.CreatedAtUtc).Then(h => h.Id));
}

internal sealed class GetHoldsQueryHandler(IPmsDbContext db, IDateTimeProvider clock, ICurrentUser currentUser)
    : IRequestHandler<GetHoldsQuery, PagedResponse<HoldListItem>>
{
    public async Task<PagedResponse<HoldListItem>> Handle(GetHoldsQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var now = clock.UtcNow;
        var q = db.InventoryHolds.AsNoTracking();
        if (request.Status is { } s) q = q.Where(h => h.Status == s.Map<D.HoldStatus>());
        if (request.RoomTypeId is { } t) q = q.Where(h => h.RoomTypeId == t);
        if (request.From is { } f) q = q.Where(h => h.Departure > f);
        if (request.To is { } to) q = q.Where(h => h.Arrival <= to);
        if (request.Term is { } term) q = q.Where(h => h.Reason.ToLower().Contains(term.ToLower()));

        var page = await GetHoldsQuery.Sorts.Apply(q, request)
            .Select(h => new
            {
                h.Id, h.RoomTypeId, Code = db.RoomTypes.Where(x => x.Id == h.RoomTypeId).Select(x => x.Code).FirstOrDefault(),
                h.Arrival, h.Departure, h.Rooms, h.ExpiresAtUtc, h.Reason, h.GuestId,
                Guest = db.Guests.Where(g => g.Id == h.GuestId).Select(g => g.FirstName + " " + g.LastName).FirstOrDefault(),
                Company = db.CompanyProfiles.Where(c => c.Id == h.CompanyId).Select(c => c.Name).FirstOrDefault(),
                Group = db.Groups.Where(g => g.Id == h.GroupId).Select(g => g.Code).FirstOrDefault(),
                h.Status, h.ClosedAtUtc, h.CloseReason, h.ReservationId, h.CreatedAtUtc,
            })
            .ToPagedResultAsync(request, cancellationToken);
        return page.Map(h => new HoldListItem(h.Id, h.RoomTypeId, h.Code ?? "?", h.Arrival, h.Departure, h.Rooms, h.ExpiresAtUtc, h.Reason, h.GuestId,
            h.Guest ?? h.Company ?? h.Group, h.Status.Map<HoldStatus>(), h.Status == D.HoldStatus.Active && h.ExpiresAtUtc > now,
            h.ClosedAtUtc, h.CloseReason, h.ReservationId, h.CreatedAtUtc));
    }
}

public sealed record CreateHoldCommand(HoldRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Holds;
}

internal sealed class CreateHoldCommandValidator : AbstractValidator<CreateHoldCommand>
{
    public CreateHoldCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().MustAsync((id, ct) => db.RoomTypes.AnyAsync(t => t.Id == id && t.IsActive, ct))
            .WithMessage("Room type not found.").OverridePropertyName(nameof(HoldRequest.RoomTypeId));
        RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
            .OverridePropertyName(nameof(HoldRequest.Departure));
        RuleFor(x => x.Data.Rooms).InclusiveBetween(1, D.InventoryHold.MaxRooms).OverridePropertyName(nameof(HoldRequest.Rooms));
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).OverridePropertyName(nameof(HoldRequest.Reason));
        RuleFor(x => x.Data.GuestId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.Guests.AnyAsync(g => g.Id == id && g.IsActive, ct))
            .WithMessage("Guest not found.").OverridePropertyName(nameof(HoldRequest.GuestId));
        RuleFor(x => x.Data.CompanyId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.CompanyProfiles.AnyAsync(g => g.Id == id && g.IsActive, ct))
            .WithMessage("Company not found.").OverridePropertyName(nameof(HoldRequest.CompanyId));
        RuleFor(x => x.Data.GroupId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.Groups.AnyAsync(g => g.Id == id, ct))
            .WithMessage("Group not found.").OverridePropertyName(nameof(HoldRequest.GroupId));
    }
}

internal sealed class CreateHoldCommandHandler(
    IPmsDbContext db, BookingService booking, ITransactionRunner tx, IBusinessDateProvider businessDates, ICurrentUser currentUser)
    : IRequestHandler<CreateHoldCommand, Guid>
{
    public async Task<Guid> Handle(CreateHoldCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        return await tx.RunAsync(async ct =>
        {
            var now = booking.Now;
            var hold = new D.InventoryHold(propertyId, d.RoomTypeId, d.Arrival, d.Departure, d.Rooms,
                d.ExpiresAtUtc ?? now.AddHours(D.InventoryHold.DefaultHours), d.Reason, now, await businessDates.GetBusinessDateAsync(propertyId, ct));
            hold.SetFor(d.GuestId, d.CompanyId, d.GroupId);
            var sell = await booking.SellContextAsync(d.GroupId, null, ct);
            await booking.LockAndCheckAsync(propertyId, d.Arrival, d.Departure, new Dictionary<Guid, int> { [d.RoomTypeId] = d.Rooms }, sell,
                AvailabilityExclusions.None, d.OverbookReason, ct);
            db.InventoryHolds.Add(hold);
            InventoryChanges.Record(db, propertyId, d.RoomTypeId, d.Arrival, d.Departure, "Hold created", now);
            await db.SaveChangesAsync(ct);
            return hold.Id;
        }, cancellationToken);
    }
}

public sealed record ReleaseHoldCommand(Guid Id, string Reason) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Holds;
}

internal sealed class ReleaseHoldCommandValidator : AbstractValidator<ReleaseHoldCommand>
{
    public ReleaseHoldCommandValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
}

internal sealed class ReleaseHoldCommandHandler(IPmsDbContext db, IDateTimeProvider clock, ICurrentUser currentUser, WaitlistMatcher waitlist)
    : IRequestHandler<ReleaseHoldCommand, Unit>
{
    public async Task<Unit> Handle(ReleaseHoldCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var hold = await db.InventoryHolds.SingleOrDefaultAsync(h => h.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Hold", request.Id);
        hold.Release(request.Reason, clock.UtcNow);
        InventoryChanges.Record(db, propertyId, hold.RoomTypeId, hold.Arrival, hold.Departure, "Hold released", clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await waitlist.MatchAsync(propertyId, cancellationToken);
        return Unit.Value;
    }
}

// ================================================================ Waitlist and lost demand (doc 2(c), 8(f)(2))

public sealed record GetWaitlistQuery : PagedQuery, IRequest<PagedResponse<WaitlistItem>>, IRequirePermission
{
    public WaitlistStatus? Status { get; init; }
    public Guid? RoomTypeId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public string RequiredPermission => Permissions.Reservations.Read;

    public static readonly SortMap<D.WaitlistEntry> Sorts = new("arrival",
        SortMap<D.WaitlistEntry>.Key("arrival", w => w.Arrival).Then(w => w.Id),
        SortMap<D.WaitlistEntry>.Key("requested", w => w.CreatedAtUtc).Then(w => w.Id),
        SortMap<D.WaitlistEntry>.Key("name", w => w.ContactName).Then(w => w.Id));
}

internal sealed class GetWaitlistQueryHandler(IPmsDbContext db, IAvailabilityService availability, ICurrentUser currentUser)
    : IRequestHandler<GetWaitlistQuery, PagedResponse<WaitlistItem>>
{
    public async Task<PagedResponse<WaitlistItem>> Handle(GetWaitlistQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var q = db.WaitlistEntries.AsNoTracking();
        if (request.Status is { } s) q = q.Where(w => w.Status == s.Map<D.WaitlistStatus>());
        if (request.RoomTypeId is { } t) q = q.Where(w => w.RoomTypeId == t);
        if (request.From is { } f) q = q.Where(w => w.Departure > f);
        if (request.To is { } to) q = q.Where(w => w.Arrival <= to);
        if (request.Term is { } term)
            q = q.Where(w => w.ContactName.ToLower().Contains(term.ToLower()) || (w.Email != null && w.Email.ToLower().Contains(term.ToLower())));

        var page = await GetWaitlistQuery.Sorts.Apply(q, request)
            .Select(w => new
            {
                Entry = w,
                Code = db.RoomTypes.Where(x => x.Id == w.RoomTypeId).Select(x => x.Code).FirstOrDefault(),
                Channel = db.Channels.Where(c => c.Id == w.ChannelId).Select(c => c.Name).FirstOrDefault(),
            })
            .ToPagedResultAsync(request, cancellationToken);

        var open = page.Items.Where(i => i.Entry.Status is D.WaitlistStatus.Waiting or D.WaitlistStatus.Available).Select(i => i.Entry).ToList();
        D.AvailabilityCalculator? calc = null;
        if (open.Count > 0)
            calc = await availability.LoadAsync(propertyId, open.Min(e => e.Arrival), open.Max(e => e.Departure).AddDays(-1),
                open.Select(e => e.RoomTypeId).Distinct().ToList(), null, cancellationToken);

        return page.Map(i =>
        {
            var w = i.Entry;
            var free = calc is not null && open.Contains(w) ? Math.Max(0, calc.MinSellable(w.RoomTypeId, w.Arrival, w.Departure, D.SellContext.General)) : 0;
            return new WaitlistItem(w.Id, w.Arrival, w.Departure, w.RoomTypeId, i.Code ?? "?", w.Rooms, w.Adults, w.Children, w.GuestId, w.ContactName,
                w.Phone, w.Email, i.Channel, w.Notes, w.Status.Map<WaitlistStatus>(), w.RequestedOn, w.AvailableSinceUtc, w.ReservationId, free);
        });
    }
}

public sealed record CreateWaitlistEntryCommand(WaitlistRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Holds;
}

internal sealed class CreateWaitlistEntryCommandValidator : AbstractValidator<CreateWaitlistEntryCommand>
{
    public CreateWaitlistEntryCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().MustAsync((id, ct) => db.RoomTypes.AnyAsync(t => t.Id == id && t.IsActive, ct))
            .WithMessage("Room type not found.").OverridePropertyName(nameof(WaitlistRequest.RoomTypeId));
        RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
            .OverridePropertyName(nameof(WaitlistRequest.Departure));
        RuleFor(x => x.Data.Rooms).InclusiveBetween(1, D.Reservation.MaxRooms).OverridePropertyName(nameof(WaitlistRequest.Rooms));
        RuleFor(x => x.Data.Adults).InclusiveBetween(1, 20).OverridePropertyName(nameof(WaitlistRequest.Adults));
        RuleFor(x => x.Data.Children).InclusiveBetween(0, 20).OverridePropertyName(nameof(WaitlistRequest.Children));
        RuleFor(x => x.Data.ContactName).NotEmpty().MaximumLength(200).OverridePropertyName(nameof(WaitlistRequest.ContactName));
        RuleFor(x => x.Data.Phone).MaximumLength(32).OverridePropertyName(nameof(WaitlistRequest.Phone));
        RuleFor(x => x.Data.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Data.Email))
            .OverridePropertyName(nameof(WaitlistRequest.Email));
        RuleFor(x => x.Data.Notes).MaximumLength(2000).OverridePropertyName(nameof(WaitlistRequest.Notes));
        RuleFor(x => x.Data).Must(d => !string.IsNullOrWhiteSpace(d.Phone) || !string.IsNullOrWhiteSpace(d.Email) || d.GuestId is not null)
            .WithMessage("Give a phone number or email, or pick a guest, so the guest can be contacted.").OverridePropertyName(nameof(WaitlistRequest.Phone));
        RuleFor(x => x.Data.GuestId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.Guests.AnyAsync(g => g.Id == id && g.IsActive, ct))
            .WithMessage("Guest not found.").OverridePropertyName(nameof(WaitlistRequest.GuestId));
        RuleFor(x => x.Data.ChannelId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.Channels.AnyAsync(g => g.Id == id, ct))
            .WithMessage("Channel not found.").OverridePropertyName(nameof(WaitlistRequest.ChannelId));
    }
}

internal sealed class CreateWaitlistEntryCommandHandler(IPmsDbContext db, IBusinessDateProvider businessDates, ICurrentUser currentUser, WaitlistMatcher matcher)
    : IRequestHandler<CreateWaitlistEntryCommand, Guid>
{
    public async Task<Guid> Handle(CreateWaitlistEntryCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var entry = new D.WaitlistEntry(propertyId, d.Arrival, d.Departure, d.RoomTypeId, d.Rooms, d.Adults, d.Children, d.ContactName,
            await businessDates.GetBusinessDateAsync(propertyId, cancellationToken));
        entry.SetContact(d.GuestId, d.Phone, d.Email, d.ChannelId, d.Notes);
        db.WaitlistEntries.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        await matcher.MatchAsync(propertyId, cancellationToken);
        return entry.Id;
    }
}

public sealed record SetWaitlistStatusCommand(Guid Id, WaitlistStatusRequest Data) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Holds;
}

internal sealed class SetWaitlistStatusCommandValidator : AbstractValidator<SetWaitlistStatusCommand>
{
    public SetWaitlistStatusCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Status).Must(s => s is WaitlistStatus.Booked or WaitlistStatus.Cancelled)
            .WithMessage("Set an entry to Booked or Cancelled.").OverridePropertyName(nameof(WaitlistStatusRequest.Status));
        RuleFor(x => x.Data.ReservationId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.Reservations.AnyAsync(r => r.Id == id, ct))
            .WithMessage("Reservation not found.").OverridePropertyName(nameof(WaitlistStatusRequest.ReservationId));
    }
}

internal sealed class SetWaitlistStatusCommandHandler(IPmsDbContext db) : IRequestHandler<SetWaitlistStatusCommand, Unit>
{
    public async Task<Unit> Handle(SetWaitlistStatusCommand request, CancellationToken cancellationToken)
    {
        var entry = await db.WaitlistEntries.SingleOrDefaultAsync(w => w.Id == request.Id, cancellationToken)
                    ?? throw new NotFoundException("Waitlist entry", request.Id);
        if (request.Data.Status == WaitlistStatus.Booked) entry.MarkBooked(request.Data.ReservationId);
        else entry.Cancel();
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// Marks waiting entries Available when their whole stay fits (and back to Waiting when it no longer does); expires entries whose
/// arrival has passed. Runs after every release and from the periodic job. Nothing is sent to the guest: staff call them.
/// </summary>
public sealed class WaitlistMatcher(IPmsDbContext db, IAvailabilityService availability, IBusinessDateProvider businessDates, IDateTimeProvider clock)
{
    public async Task<int> MatchAsync(Guid propertyId, CancellationToken cancellationToken)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var now = clock.UtcNow;
        var open = await db.WaitlistEntries
            .Where(w => w.PropertyId == propertyId && (w.Status == D.WaitlistStatus.Waiting || w.Status == D.WaitlistStatus.Available))
            .ToListAsync(cancellationToken);
        if (open.Count == 0) return 0;

        var changed = 0;
        foreach (var e in open.Where(e => e.Expire(businessDate))) changed++;
        var live = open.Where(e => e.Status is D.WaitlistStatus.Waiting or D.WaitlistStatus.Available).ToList();
        if (live.Count > 0)
        {
            var calc = await availability.LoadAsync(propertyId, live.Min(e => e.Arrival), live.Max(e => e.Departure).AddDays(-1),
                live.Select(e => e.RoomTypeId).Distinct().ToList(), null, cancellationToken);
            foreach (var e in live)
            {
                var fits = calc.MinSellable(e.RoomTypeId, e.Arrival, e.Departure, D.SellContext.General) >= e.Rooms;
                if (fits ? e.MarkAvailable(now) : e.MarkWaiting()) changed++;
            }
        }
        if (changed > 0) await db.SaveChangesAsync(cancellationToken);
        return changed;
    }
}

public sealed record GetLostDemandQuery : PagedQuery, IRequest<PagedResponse<LostDemandItem>>, IRequirePermission
{
    public LostDemandKind? Kind { get; init; }
    public LostDemandReason? Reason { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public string RequiredPermission => Permissions.Reservations.Read;

    public static readonly SortMap<D.LostDemand> Sorts = new("recorded",
        SortMap<D.LostDemand>.Key("recorded", x => x.CreatedAtUtc).Then(x => x.Id),
        SortMap<D.LostDemand>.Key("arrival", x => x.Arrival).Then(x => x.Id));
}

internal sealed class GetLostDemandQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetLostDemandQuery, PagedResponse<LostDemandItem>>
{
    public async Task<PagedResponse<LostDemandItem>> Handle(GetLostDemandQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.LostDemand.AsNoTracking();
        if (request.Kind is { } k) q = q.Where(x => x.Kind == k.Map<D.LostDemandKind>());
        if (request.Reason is { } r) q = q.Where(x => x.Reason == r.Map<D.LostDemandReason>());
        if (request.From is { } f) q = q.Where(x => x.Arrival >= f);
        if (request.To is { } to) q = q.Where(x => x.Arrival <= to);
        if (request.Term is { } term) q = q.Where(x => (x.ContactName != null && x.ContactName.ToLower().Contains(term.ToLower()))
                                                     || (x.Notes != null && x.Notes.ToLower().Contains(term.ToLower())));
        var page = await GetLostDemandQuery.Sorts.Apply(q, request)
            .Select(x => new
            {
                Row = x,
                Type = db.RoomTypes.Where(t => t.Id == x.RoomTypeId).Select(t => t.Code).FirstOrDefault(),
                Plan = db.RatePlans.Where(t => t.Id == x.RatePlanId).Select(t => t.Code).FirstOrDefault(),
                Channel = db.Channels.Where(c => c.Id == x.ChannelId).Select(c => c.Name).FirstOrDefault(),
                By = db.Users.Where(u => u.Id == x.CreatedBy).Select(u => u.UserName).FirstOrDefault(),
            })
            .ToPagedResultAsync(request, cancellationToken);
        return page.Map(i => new LostDemandItem(i.Row.Id, i.Row.Kind.Map<LostDemandKind>(), i.Row.Reason.Map<LostDemandReason>(), i.Row.Arrival, i.Row.Departure,
            i.Row.Departure.DayNumber - i.Row.Arrival.DayNumber, i.Row.Rooms, i.Row.Adults, i.Type, i.Plan, i.Row.ContactName, i.Channel, i.Row.QuotedTotal,
            i.Row.Notes, i.Row.RecordedOn, i.By));
    }
}

public sealed record RecordLostDemandCommand(LostDemandRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Create;
}

internal sealed class RecordLostDemandCommandValidator : AbstractValidator<RecordLostDemandCommand>
{
    public RecordLostDemandCommandValidator()
    {
        RuleFor(x => x.Data.Kind).IsInEnum().OverridePropertyName(nameof(LostDemandRequest.Kind));
        RuleFor(x => x.Data.Reason).IsInEnum().OverridePropertyName(nameof(LostDemandRequest.Reason));
        RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
            .OverridePropertyName(nameof(LostDemandRequest.Departure));
        RuleFor(x => x.Data.Rooms).InclusiveBetween(1, 999).OverridePropertyName(nameof(LostDemandRequest.Rooms));
        RuleFor(x => x.Data.Adults).InclusiveBetween(1, 999).OverridePropertyName(nameof(LostDemandRequest.Adults));
        RuleFor(x => x.Data.ContactName).MaximumLength(200).OverridePropertyName(nameof(LostDemandRequest.ContactName));
        RuleFor(x => x.Data.Notes).MaximumLength(2000).OverridePropertyName(nameof(LostDemandRequest.Notes));
        RuleFor(x => x.Data.QuotedTotal).InclusiveBetween(0m, 100_000_000m).OverridePropertyName(nameof(LostDemandRequest.QuotedTotal));
    }
}

internal sealed class RecordLostDemandCommandHandler(IPmsDbContext db, IBusinessDateProvider businessDates, ICurrentUser currentUser)
    : IRequestHandler<RecordLostDemandCommand, Guid>
{
    public async Task<Guid> Handle(RecordLostDemandCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var row = new D.LostDemand(propertyId, d.Kind.Map<D.LostDemandKind>(), d.Reason.Map<D.LostDemandReason>(), d.Arrival, d.Departure, d.Rooms, d.Adults,
            await businessDates.GetBusinessDateAsync(propertyId, cancellationToken));
        // References that no longer resolve in this property are dropped rather than refused: lost demand is a note, not a booking.
        var type = d.RoomTypeId is { } t && await db.RoomTypes.AnyAsync(x => x.Id == t, cancellationToken) ? t : (Guid?)null;
        var plan = d.RatePlanId is { } p && await db.RatePlans.AnyAsync(x => x.Id == p, cancellationToken) ? p : (Guid?)null;
        var guest = d.GuestId is { } g && await db.Guests.AnyAsync(x => x.Id == g, cancellationToken) ? g : (Guid?)null;
        var channel = d.ChannelId is { } c && await db.Channels.AnyAsync(x => x.Id == c, cancellationToken) ? c : (Guid?)null;
        row.SetDetails(type, plan, guest, d.ContactName, channel, d.QuotedTotal, d.Notes);
        db.LostDemand.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return row.Id;
    }
}

// ================================================================ Channel allocations (doc 2(g))

public sealed record GetChannelAllocationsQuery(ChannelAllocationQuery Data) : IRequest<ChannelAllocationGridResponse>, IRequirePermission
{
    public const int MaxNights = 62;
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetChannelAllocationsQueryValidator : AbstractValidator<GetChannelAllocationsQuery>
{
    public GetChannelAllocationsQueryValidator()
    {
        RuleFor(x => x.Data.To).GreaterThanOrEqualTo(x => x.Data.From).WithMessage("'to' must not be before 'from'.")
            .Must((x, to) => to.DayNumber - x.Data.From.DayNumber < GetChannelAllocationsQuery.MaxNights)
            .WithMessage($"Show at most {GetChannelAllocationsQuery.MaxNights} nights.").OverridePropertyName(nameof(ChannelAllocationQuery.To));
    }
}

internal sealed class GetChannelAllocationsQueryHandler(IPmsDbContext db, IBusinessDateProvider businessDates,
    ICurrentUser currentUser) : IRequestHandler<GetChannelAllocationsQuery, ChannelAllocationGridResponse>
{
    public async Task<ChannelAllocationGridResponse> Handle(GetChannelAllocationsQuery request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var q = db.ChannelAllocations.AsNoTracking().Where(a => a.Date >= d.From && a.Date <= d.To && a.Rooms > 0);
        if (d.ChannelId is { } c) q = q.Where(a => a.ChannelId == c);
        var rows = await q.ToListAsync(cancellationToken);
        var channels = await db.Channels.AsNoTracking().ToDictionaryAsync(x => x.Id, cancellationToken);
        var types = await db.RoomTypes.AsNoTracking().ToDictionaryAsync(x => x.Id, cancellationToken);

        // Pickup per channel, type and night = the channel's own sold rooms.
        var picked = new Dictionary<(Guid, Guid, DateOnly), int>();
        if (rows.Count > 0)
        {
            var channelIds = rows.Select(r => r.ChannelId).Distinct().ToList();
            var sold = await (
                from n in db.ReservationNights
                join rr in db.ReservationRooms on n.ReservationRoomId equals rr.Id
                join r in db.Reservations on rr.ReservationId equals r.Id
                where n.Date >= d.From && n.Date <= d.To && !rr.IsCancelled && r.ChannelId != null && channelIds.Contains(r.ChannelId.Value)
                      && (r.Status == D.ReservationStatus.Tentative || r.Status == D.ReservationStatus.OnHold
                          || r.Status == D.ReservationStatus.Confirmed || r.Status == D.ReservationStatus.CheckedIn)
                group n by new { Channel = r.ChannelId!.Value, n.RoomTypeId, n.Date } into g
                select new { g.Key.Channel, g.Key.RoomTypeId, g.Key.Date, Count = g.Count() }).ToListAsync(cancellationToken);
            picked = sold.ToDictionary(x => (x.Channel, x.RoomTypeId, x.Date), x => x.Count);
        }

        var result = rows.GroupBy(r => (r.ChannelId, r.RoomTypeId))
            .Select(g => new ChannelAllocationRow(g.Key.ChannelId, channels[g.Key.ChannelId].Code, channels[g.Key.ChannelId].Name,
                channels[g.Key.ChannelId].FreeSell, g.Key.RoomTypeId, types[g.Key.RoomTypeId].Code,
                g.OrderBy(a => a.Date).Select(a => new ChannelAllocationCell(a.Date, a.Rooms, picked.GetValueOrDefault((a.ChannelId, a.RoomTypeId, a.Date)),
                    a.Mode.Map<AllocationMode>(), a.ReleaseDays, a.SetsAside(businessDate))).ToList()))
            .OrderBy(r => r.ChannelCode).ThenBy(r => r.RoomTypeCode).ToList();
        return new ChannelAllocationGridResponse(d.From, d.To, businessDate, result);
    }
}

public sealed record SetChannelAllocationsCommand(SetChannelAllocationsRequest Data) : IRequest<SetChannelAllocationsResponse>, IRequirePermission
{
    public const int MaxNights = 400;
    public string RequiredPermission => Permissions.Reservations.ChannelAllocate;
}

internal sealed class SetChannelAllocationsCommandValidator : AbstractValidator<SetChannelAllocationsCommand>
{
    public SetChannelAllocationsCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.ChannelId).NotEmpty().MustAsync((id, ct) => db.Channels.AnyAsync(c => c.Id == id && c.IsActive, ct))
            .WithMessage("Channel not found.").OverridePropertyName(nameof(SetChannelAllocationsRequest.ChannelId));
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().MustAsync((id, ct) => db.RoomTypes.AnyAsync(t => t.Id == id && t.IsActive, ct))
            .WithMessage("Room type not found.").OverridePropertyName(nameof(SetChannelAllocationsRequest.RoomTypeId));
        RuleFor(x => x.Data.To).GreaterThanOrEqualTo(x => x.Data.From).WithMessage("'to' must not be before 'from'.")
            .Must((x, to) => to.DayNumber - x.Data.From.DayNumber < SetChannelAllocationsCommand.MaxNights)
            .WithMessage($"Set at most {SetChannelAllocationsCommand.MaxNights} nights at a time.").OverridePropertyName(nameof(SetChannelAllocationsRequest.To));
        RuleFor(x => x.Data.Rooms).InclusiveBetween(0, 999).OverridePropertyName(nameof(SetChannelAllocationsRequest.Rooms));
        RuleFor(x => x.Data.ReleaseDays).InclusiveBetween(0, 365).OverridePropertyName(nameof(SetChannelAllocationsRequest.ReleaseDays));
        RuleFor(x => x.Data.Mode).IsInEnum().OverridePropertyName(nameof(SetChannelAllocationsRequest.Mode));
        RuleFor(x => x.Data.Weekdays).Must(w => w is null || w.All(d => d is >= 0 and <= 6))
            .WithMessage("Weekdays are 0 (Sunday) to 6 (Saturday).").OverridePropertyName(nameof(SetChannelAllocationsRequest.Weekdays));
    }
}

internal sealed class SetChannelAllocationsCommandHandler(
    IPmsDbContext db, BookingService booking, ITransactionRunner tx, ICurrentUser currentUser)
    : IRequestHandler<SetChannelAllocationsCommand, SetChannelAllocationsResponse>
{
    public async Task<SetChannelAllocationsResponse> Handle(SetChannelAllocationsCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var days = d.Weekdays is { Count: > 0 } w ? w.Select(x => (DayOfWeek)x).ToHashSet() : null;
        var dates = new List<DateOnly>();
        for (var x = d.From; x <= d.To; x = x.AddDays(1))
            if (days is null || days.Contains(x.DayOfWeek)) dates.Add(x);
        var mode = d.Mode.Map<D.AllocationMode>();

        return await tx.RunAsync(async ct =>
        {
            var existing = await db.ChannelAllocations
                .Where(a => a.ChannelId == d.ChannelId && a.RoomTypeId == d.RoomTypeId && a.Date >= d.From && a.Date <= d.To)
                .ToDictionaryAsync(a => a.Date, ct);
            var changed = 0;
            var raised = new List<DateOnly>();
            foreach (var date in dates)
            {
                if (existing.TryGetValue(date, out var row))
                {
                    if (row.Rooms == d.Rooms && row.Mode == mode && row.ReleaseDays == d.ReleaseDays) continue;
                    if (mode == D.AllocationMode.Hard && (row.Mode != D.AllocationMode.Hard || d.Rooms > row.Rooms)) raised.Add(date);
                    row.Set(d.Rooms, mode, d.ReleaseDays);
                }
                else
                {
                    if (d.Rooms == 0) continue;
                    if (mode == D.AllocationMode.Hard) raised.Add(date);
                    db.ChannelAllocations.Add(new D.ChannelAllocation(propertyId, d.ChannelId, d.RoomTypeId, date, d.Rooms, mode, d.ReleaseDays));
                }
                changed++;
            }

            // Raising a hard allocation sets rooms aside, so it is checked like a booking: lock the nights, save, and refuse
            // (rolling back) if any raised night would go below zero.
            if (raised.Count > 0)
            {
                await booking.LockAsync(propertyId, raised.Select(x => (d.RoomTypeId, x)), ct);
                await db.SaveChangesAsync(ct);
                var calc = await booking.LoadAvailabilityAsync(propertyId, raised.Min(), raised.Max(), d.RoomTypeId, ct);
                var shortNights = raised.Where(x => calc.Day(d.RoomTypeId, x).Available < 0).ToList();
                if (shortNights.Count > 0)
                    throw new ConflictException("Not enough free rooms to set aside on "
                        + string.Join(", ", shortNights.Take(5).Select(x => x.ToString("yyyy-MM-dd"))) + (shortNights.Count > 5 ? " …" : "") + ".",
                        ReservationErrorCodes.NoAvailability);
            }

            if (changed > 0) InventoryChanges.Record(db, propertyId, d.RoomTypeId, d.From, d.To.AddDays(1), "Channel allocation changed", booking.Now);
            await db.SaveChangesAsync(ct);
            return new SetChannelAllocationsResponse(dates.Count, changed);
        }, cancellationToken);
    }
}
