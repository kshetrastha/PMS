using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Rates;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using D = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reservations;

// ---------- List ----------

public sealed record GetReservationsQuery : PagedQuery, IRequest<PagedResponse<ReservationListItem>>, IRequirePermission
{
    public ReservationStatus? Status { get; init; }
    public DateOnly? ArrivalFrom { get; init; }
    public DateOnly? ArrivalTo { get; init; }
    public DateOnly? DepartureFrom { get; init; }
    public DateOnly? DepartureTo { get; init; }
    public DateOnly? BookedFrom { get; init; }
    public DateOnly? BookedTo { get; init; }
    public Guid? SourceOfBusinessId { get; init; }
    public Guid? BusinessSegmentId { get; init; }
    public Guid? ChannelId { get; init; }
    public Guid? GroupId { get; init; }
    public Guid? GuestId { get; init; }
    public string RequiredPermission => Permissions.Reservations.Read;

    public static readonly SortMap<D.Reservation> Sorts = new("arrival",
        SortMap<D.Reservation>.Key("arrival", r => r.Arrival).Then(r => r.ConfirmationNumber),
        SortMap<D.Reservation>.Key("departure", r => r.Departure).Then(r => r.ConfirmationNumber),
        SortMap<D.Reservation>.Key("booked", r => r.CreatedAtUtc),
        SortMap<D.Reservation>.Key("confirmation", r => r.ConfirmationNumber),
        SortMap<D.Reservation>.Key("status", r => r.Status).Then(r => r.Arrival));
}

internal sealed class GetReservationsQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetReservationsQuery, PagedResponse<ReservationListItem>>
{
    public async Task<PagedResponse<ReservationListItem>> Handle(GetReservationsQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.Reservations.AsNoTracking();
        if (request.Status is { } s) q = q.Where(r => r.Status == s.Map<D.ReservationStatus>());
        if (request.ArrivalFrom is { } af) q = q.Where(r => r.Arrival >= af);
        if (request.ArrivalTo is { } at) q = q.Where(r => r.Arrival <= at);
        if (request.DepartureFrom is { } df) q = q.Where(r => r.Departure >= df);
        if (request.DepartureTo is { } dt) q = q.Where(r => r.Departure <= dt);
        if (request.BookedFrom is { } bf) q = q.Where(r => r.BookedOn >= bf);
        if (request.BookedTo is { } bt) q = q.Where(r => r.BookedOn <= bt);
        if (request.SourceOfBusinessId is { } src) q = q.Where(r => r.SourceOfBusinessId == src);
        if (request.BusinessSegmentId is { } seg) q = q.Where(r => r.BusinessSegmentId == seg);
        if (request.ChannelId is { } ch) q = q.Where(r => r.ChannelId == ch);
        if (request.GroupId is { } grp) q = q.Where(r => r.GroupId == grp);
        if (request.GuestId is { } guest)
            q = q.Where(r => r.BookerGuestId == guest || r.Rooms.Any(rr => rr.Guests.Any(g => g.GuestId == guest)));
        if (request.Term is { } term)
        {
            // LIKE on lower-case values and the guests' name keys: the trigram indexes (Phase 10, P2) serve these.
            var like = SearchPatterns.Contains(term.ToLowerInvariant());
            var nameKey = Pms.Domain.Guests.GuestMatching.NameKey(term);
            var nameLike = SearchPatterns.Contains(nameKey);
            q = q.Where(r => EF.Functions.Like(r.ConfirmationNumber.ToLower(), like)
                             || (r.ExternalReference != null && EF.Functions.Like(r.ExternalReference.ToLower(), like))
                             || (nameKey != "" && (db.Guests.Any(g => g.Id == r.BookerGuestId && (EF.Functions.Like(g.LastNameKey, nameLike) || EF.Functions.Like(g.FirstNameKey, nameLike)))
                                 || r.Rooms.Any(rr => rr.Guests.Any(rg => db.Guests.Any(g => g.Id == rg.GuestId && EF.Functions.Like(g.LastNameKey, nameLike)))))));
        }

        var page = await GetReservationsQuery.Sorts.Apply(q, request)
            .Select(r => new
            {
                r.Id, r.ConfirmationNumber, r.BookerGuestId, r.Arrival, r.Departure, r.Status, r.CurrencyCode, r.BookedOn,
                Booker = db.Guests.Where(g => g.Id == r.BookerGuestId).Select(g => g.LastName + ", " + g.FirstName).FirstOrDefault(),
                Rooms = r.Rooms.Count(x => !x.IsCancelled),
                Types = r.Rooms.Where(x => !x.IsCancelled).Select(x => db.RoomTypes.Where(t => t.Id == x.RoomTypeId).Select(t => t.Code).FirstOrDefault()).ToList(),
                Total = r.Rooms.Where(x => !x.IsCancelled).Sum(x => x.Total.Amount),
                Source = db.SourcesOfBusiness.Where(x => x.Id == r.SourceOfBusinessId).Select(x => x.Name).FirstOrDefault(),
                Segment = db.BusinessSegments.Where(x => x.Id == r.BusinessSegmentId).Select(x => x.Name).FirstOrDefault(),
                Channel = db.Channels.Where(x => x.Id == r.ChannelId).Select(x => x.Name).FirstOrDefault(),
                Group = db.Groups.Where(x => x.Id == r.GroupId).Select(x => x.Code).FirstOrDefault(),
            })
            .ToPagedResultAsync(request, cancellationToken);
        return page.Map(r => new ReservationListItem(r.Id, r.ConfirmationNumber, r.BookerGuestId, r.Booker ?? "?", r.Arrival, r.Departure,
            r.Departure.DayNumber - r.Arrival.DayNumber, r.Rooms,
            string.Join(", ", r.Types.Where(t => t != null).GroupBy(t => t).Select(g => g.Count() > 1 ? $"{g.Count()}×{g.Key}" : g.Key)),
            r.Status.Map<ReservationStatus>(), r.Source, r.Segment, r.Channel, r.Group, r.Total, r.CurrencyCode, r.BookedOn));
    }
}

// ---------- Detail and history ----------

public sealed record GetReservationQuery(Guid Id) : IRequest<ReservationResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetReservationQueryHandler(IPmsDbContext db) : IRequestHandler<GetReservationQuery, ReservationResponse>
{
    public async Task<ReservationResponse> Handle(GetReservationQuery request, CancellationToken cancellationToken)
    {
        var r = await ReservationLoader.LoadAsync(db, request.Id, cancellationToken, tracking: false);
        var guestIds = r.Rooms.SelectMany(x => x.Guests).Select(g => g.GuestId).Append(r.BookerGuestId).Distinct().ToList();
        var guests = await db.Guests.AsNoTracking().Where(g => guestIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.FirstName + " " + g.LastName, cancellationToken);
        var typeIds = r.Rooms.Select(x => x.RoomTypeId).Distinct().ToList();
        var types = await db.RoomTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => (t.Code, t.Name), cancellationToken);
        var planIds = r.Rooms.Select(x => x.RatePlanId).Distinct().ToList();
        var plans = await db.RatePlans.AsNoTracking().Where(p => planIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code, cancellationToken);
        var roomIds = r.Rooms.Where(x => x.AssignedRoomId != null).Select(x => x.AssignedRoomId!.Value).ToList();
        var rooms = await db.Rooms.AsNoTracking().Where(x => roomIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.RoomNumber, cancellationToken);
        var names = await Names(r, cancellationToken);
        var history = await History(r, cancellationToken);
        var deposit = r.DepositDue;

        return new ReservationResponse(r.Id, r.ConfirmationNumber, r.Status.Map<ReservationStatus>(), r.StatusReason, r.OptionUntilUtc,
            r.BookerGuestId, guests.GetValueOrDefault(r.BookerGuestId, "?"), r.CompanyId, names.Company,
            r.SourceOfBusinessId, names.Source, r.ChannelId, names.Channel, r.BusinessSegmentId, names.Segment,
            r.GeographicalSegmentId, names.Geo, r.GroupId, names.Group,
            r.Arrival, r.Departure, r.Nights, r.Eta, r.SpecialRequests, r.Guarantee.Map<GuaranteeType>(), r.ExternalReference,
            r.BookedOn, r.CurrencyCode, r.Total.Amount, deposit.Amount.Amount, deposit.DueDate, r.PenaltyAmount,
            r.OverbookReason, r.RestrictionOverrideReason, r.CreatedAtUtc,
            r.Rooms.OrderBy(x => x.LineNumber).Select(x => new ReservationRoomDto(x.Id, x.LineNumber, x.RoomTypeId, types[x.RoomTypeId].Code,
                types[x.RoomTypeId].Name, x.RatePlanId, plans.GetValueOrDefault(x.RatePlanId, "?"), x.AssignedRoomId,
                x.AssignedRoomId is { } a ? rooms.GetValueOrDefault(a) : null, x.Adults, x.Children, x.Total.Amount, x.IsCancelled, x.CancelledPenalty,
                x.DepositPolicyName, x.DepositAmount, x.DepositDueDate, x.CancellationPolicyName, x.FreeCancellationUntilUtc, x.CancellationPenalty,
                x.NoShowPenalty,
                x.Guests.OrderByDescending(g => g.IsPrimary).Select(g => new ReservationRoomGuestDto(g.GuestId, guests.GetValueOrDefault(g.GuestId, "?"), g.IsPrimary)).ToList(),
                x.Nights.OrderBy(n => n.Date).Select(n => new ReservationNightDto(n.Date, n.Price.Amount, n.RoomRevenue.Amount, n.Taxes.Amount, n.Total.Amount,
                    n.ManualPriceReason)).ToList())).ToList(),
            history, D.ReservationStatusRules.AllowedFrom(r.Status).Select(s => s.Map<ReservationStatus>()).ToList(), r.IsModifiable, r.Version);
    }

    private async Task<(string? Company, string? Source, string? Channel, string? Segment, string? Geo, string? Group)> Names(D.Reservation r, CancellationToken ct) => (
        await db.CompanyProfiles.Where(x => x.Id == r.CompanyId).Select(x => x.Name).FirstOrDefaultAsync(ct),
        await db.SourcesOfBusiness.Where(x => x.Id == r.SourceOfBusinessId).Select(x => x.Name).FirstOrDefaultAsync(ct),
        await db.Channels.Where(x => x.Id == r.ChannelId).Select(x => x.Name).FirstOrDefaultAsync(ct),
        await db.BusinessSegments.Where(x => x.Id == r.BusinessSegmentId).Select(x => x.Name).FirstOrDefaultAsync(ct),
        await db.GeographicalSegments.Where(x => x.Id == r.GeographicalSegmentId).Select(x => x.Name).FirstOrDefaultAsync(ct),
        await db.Groups.Where(x => x.Id == r.GroupId).Select(x => x.Code).FirstOrDefaultAsync(ct));

    private async Task<IReadOnlyList<ReservationHistoryItem>> History(D.Reservation r, CancellationToken ct)
    {
        var by = r.History.Select(h => h.CreatedBy).Where(x => x != null).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => by.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName, ct);
        return r.History.OrderBy(h => h.CreatedAtUtc).ThenBy(h => h.Id)
            .Select(h => new ReservationHistoryItem(h.CreatedAtUtc, h.FromStatus?.Map<ReservationStatus>(), h.ToStatus.Map<ReservationStatus>(), h.Reason,
                h.CreatedBy is { } u ? users.GetValueOrDefault(u, "System") : "System")).ToList();
    }
}

public sealed record GetReservationHistoryQuery(Guid Id) : IRequest<IReadOnlyList<ReservationHistoryItem>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetReservationHistoryQueryHandler(ISender sender) : IRequestHandler<GetReservationHistoryQuery, IReadOnlyList<ReservationHistoryItem>>
{
    public async Task<IReadOnlyList<ReservationHistoryItem>> Handle(GetReservationHistoryQuery request, CancellationToken cancellationToken) =>
        (await sender.Send(new GetReservationQuery(request.Id), cancellationToken)).History;
}

// ---------- Availability ----------

public sealed record GetAvailabilityQuery(AvailabilityQuery Data) : IRequest<AvailabilityResponse>, IRequirePermission
{
    public const int MaxNights = 62;
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetAvailabilityQueryValidator : AbstractValidator<GetAvailabilityQuery>
{
    public GetAvailabilityQueryValidator()
    {
        RuleFor(x => x.Data.From).NotEmpty().OverridePropertyName(nameof(AvailabilityQuery.From));
        RuleFor(x => x.Data.To).GreaterThanOrEqualTo(x => x.Data.From).WithMessage("'to' must not be before 'from'.")
            .Must((x, to) => to.DayNumber - x.Data.From.DayNumber < GetAvailabilityQuery.MaxNights)
            .WithMessage($"Show at most {GetAvailabilityQuery.MaxNights} nights.").OverridePropertyName(nameof(AvailabilityQuery.To));
    }
}

internal sealed class GetAvailabilityQueryHandler(IPmsDbContext db, IAvailabilityService availability, BookingService booking,
    IBusinessDateProvider businessDates, ICurrentUser currentUser) : IRequestHandler<GetAvailabilityQuery, AvailabilityResponse>
{
    public async Task<AvailabilityResponse> Handle(GetAvailabilityQuery request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var typesQuery = db.RoomTypes.AsNoTracking().Where(t => t.IsActive);
        if (d.RoomTypeId is { } only) typesQuery = typesQuery.Where(t => t.Id == only);
        var types = await typesQuery.OrderBy(t => t.SortOrder).ThenBy(t => t.Code).Select(t => new { t.Id, t.Code, t.Name }).ToListAsync(cancellationToken);
        var calc = await availability.LoadAsync(propertyId, d.From, d.To, types.Select(t => t.Id).ToList(), null, cancellationToken);
        var sell = await booking.SellContextAsync(d.GroupId, d.ChannelId, cancellationToken);
        var rows = types.Select(t =>
        {
            var days = new List<AvailabilityDayDto>();
            var physical = 0;
            for (var date = d.From; date <= d.To; date = date.AddDays(1))
            {
                var day = calc.Day(t.Id, date);
                physical = day.Physical;
                var occ = day.Usable <= 0 ? 0m : Math.Round((day.Sold + day.BlockedRest) * 100m / day.Usable, 1, MidpointRounding.AwayFromZero);
                days.Add(new AvailabilityDayDto(date, day.OutOfOrder, day.Sold, day.Held, day.BlockedRest, day.AllocatedRest, day.Available,
                    calc.Sellable(t.Id, date, sell), occ));
            }
            return new AvailabilityRoomTypeDto(t.Id, t.Code, t.Name, physical, days);
        }).ToList();
        return new AvailabilityResponse(d.From, d.To, await businessDates.GetBusinessDateAsync(propertyId, cancellationToken), rows,
            d.RoomTypeId is null ? calc.Occupancy() : new Dictionary<DateOnly, decimal>());
    }
}

/// <summary>Booking wizard step 2: every room type with its availability and the rate plans that can sell it, each quoted.</summary>
public sealed record SearchAvailabilityQuery(AvailabilitySearchRequest Data) : IRequest<AvailabilitySearchResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class SearchAvailabilityQueryValidator : AbstractValidator<SearchAvailabilityQuery>
{
    public SearchAvailabilityQueryValidator()
    {
        RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
            .Must((x, dep) => dep.DayNumber - x.Data.Arrival.DayNumber <= D.Reservation.MaxNights)
            .WithMessage($"A stay can be at most {D.Reservation.MaxNights} nights.").OverridePropertyName(nameof(AvailabilitySearchRequest.Departure));
        RuleFor(x => x.Data.Adults).InclusiveBetween(1, 20).OverridePropertyName(nameof(AvailabilitySearchRequest.Adults));
        RuleFor(x => x.Data.Children).InclusiveBetween(0, 20).OverridePropertyName(nameof(AvailabilitySearchRequest.Children));
        RuleFor(x => x.Data.Rooms).InclusiveBetween(1, D.Reservation.MaxRooms).OverridePropertyName(nameof(AvailabilitySearchRequest.Rooms));
        RuleFor(x => x.Data.Nationality).Matches("^[A-Za-z]{2}$").When(x => !string.IsNullOrWhiteSpace(x.Data.Nationality))
            .WithMessage("Use a two-letter ISO country code, e.g. MY.").OverridePropertyName(nameof(AvailabilitySearchRequest.Nationality));
    }
}

internal sealed class SearchAvailabilityQueryHandler(IPmsDbContext db, IAvailabilityService availability, BookingService booking, PricingDataLoader loader,
    ICurrentUser currentUser) : IRequestHandler<SearchAvailabilityQuery, AvailabilitySearchResponse>
{
    public async Task<AvailabilitySearchResponse> Handle(SearchAvailabilityQuery request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var nationality = string.IsNullOrWhiteSpace(d.Nationality) ? null : d.Nationality.Trim().ToUpperInvariant();
        var types = await db.RoomTypes.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.SortOrder).ThenBy(t => t.Code).ToListAsync(cancellationToken);
        var calc = await availability.LoadAsync(propertyId, d.Arrival, d.Departure.AddDays(-1), types.Select(t => t.Id).ToList(), null, cancellationToken);
        var sell = await booking.SellContextAsync(d.GroupId, d.ChannelId, cancellationToken);

        // Active plans valid for the stay; a channel sees its own plans and the general ones, others see the general ones only.
        var plans = await db.RatePlans.AsNoTracking().Include(p => p.RoomTypes)
            .Where(p => p.IsActive && (p.ValidFrom == null || p.ValidFrom <= d.Arrival) && (p.ValidTo == null || p.ValidTo >= d.Arrival)
                        && (p.ChannelId == null || p.ChannelId == d.ChannelId))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Code).ToListAsync(cancellationToken);
        if (d.GroupId is { } g)
        {
            var groupPlan = await db.Groups.Where(x => x.Id == g).Select(x => x.RatePlanId).SingleOrDefaultAsync(cancellationToken);
            plans = plans.Where(p => p.Id == groupPlan).ToList();
        }

        var quotesByPlan = new Dictionary<Guid, Dictionary<Guid, Domain.Rates.Pricing.RateQuote>>();
        foreach (var plan in plans)
        {
            var typeIds = plan.RoomTypes.Select(r => r.RoomTypeId).Where(id => types.Any(t => t.Id == id)).ToList();
            if (typeIds.Count == 0) continue;
            var ctx = await loader.LoadAsync(propertyId, plan.Id, typeIds, d.Arrival, d.Departure, withTaxes: true, cancellationToken);
            quotesByPlan[plan.Id] = ctx.RoomTypes.ToDictionary(t => t.Id, t => Domain.Rates.Pricing.RateCalculator.Quote(ctx.For(t),
                new Domain.Rates.Pricing.QuoteInput(d.Arrival, d.Departure, d.Adults, d.Children, nationality)));
        }

        var nights = d.Departure.DayNumber - d.Arrival.DayNumber;
        var options = types.Select(t =>
        {
            var fits = t.MaxAdults >= d.Adults && t.MaxOccupancy >= d.Adults + d.Children;
            var rates = plans.Where(p => quotesByPlan.TryGetValue(p.Id, out var q) && q.ContainsKey(t.Id)).Select(p =>
            {
                var q = quotesByPlan[p.Id][t.Id];
                return new RateOptionDto(p.Id, p.Code, p.Name, q.CurrencyCode, q.Total, Math.Round(q.Total / nights, 2, MidpointRounding.AwayFromZero),
                    q.Sellable, q.Violations.Select(v => v.Message).Distinct().ToList(),
                    q.Deposit is { } dep ? new QuoteDepositDto(dep.Amount, dep.DueDate, dep.PolicyName) : null,
                    q.Cancellation is { } c ? new QuoteCancellationDto(c.PolicyName, c.FreeUntilLocal, c.FreeUntilUtc, c.Penalty, c.NoShowPenalty) : null);
            }).ToList();
            return new AvailabilityOptionDto(t.Id, t.Code, t.Name, t.MaxOccupancy, fits, calc.MinSellable(t.Id, d.Arrival, d.Departure, sell), rates);
        }).ToList();
        return new AvailabilitySearchResponse(d.Arrival, d.Departure, nights, d.Rooms, options);
    }
}

// ---------- Guest stay history and merge (Phase 3 hooks) ----------

/// <summary>Every reservation where the guest is the booker or stays in a room, newest arrival first, with its status.</summary>
internal sealed class ReservationStayHistoryProvider(IPmsDbContext db) : IGuestStayHistoryProvider
{
    public async Task<PagedResponse<GuestStayItem>> GetStaysAsync(Guid guestId, int page, int pageSize, CancellationToken cancellationToken)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, ListQuery.MaxPageSize);
        var q = db.Reservations.AsNoTracking()
            .Where(r => r.BookerGuestId == guestId || r.Rooms.Any(rr => rr.Guests.Any(g => g.GuestId == guestId)));
        var total = await q.CountAsync(cancellationToken);
        var rows = await q.OrderByDescending(r => r.Arrival).ThenByDescending(r => r.CreatedAtUtc)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new
            {
                r.Id, r.ConfirmationNumber, r.Arrival, r.Departure, r.CurrencyCode, r.Status,
                // The guest's own room if they stay in one, else the first room.
                Room = r.Rooms.Where(x => !x.IsCancelled).OrderBy(x => x.Guests.Any(g => g.GuestId == guestId) ? 0 : 1).ThenBy(x => x.LineNumber)
                    .Select(x => new
                    {
                        Type = db.RoomTypes.Where(t => t.Id == x.RoomTypeId).Select(t => t.Code).FirstOrDefault(),
                        Plan = db.RatePlans.Where(p => p.Id == x.RatePlanId).Select(p => p.Code).FirstOrDefault(),
                        Number = db.Rooms.Where(rm => rm.Id == x.AssignedRoomId).Select(rm => rm.RoomNumber).FirstOrDefault(),
                    }).FirstOrDefault(),
                RoomCount = r.Rooms.Count(x => !x.IsCancelled),
                Total = r.Rooms.Where(x => !x.IsCancelled).Sum(x => x.Total.Amount),
            }).ToListAsync(cancellationToken);
        var items = rows.Select(r => new GuestStayItem(r.Id, r.ConfirmationNumber, r.Arrival, r.Departure, r.Departure.DayNumber - r.Arrival.DayNumber,
            (r.Room?.Type ?? "?") + (r.RoomCount > 1 ? $" (+{r.RoomCount - 1})" : ""), r.Room?.Number, r.Room?.Plan ?? "?", r.Total, r.CurrencyCode,
            r.Status.ToString())).ToList();
        return new PagedResponse<GuestStayItem>(items, total, page, pageSize, (int)Math.Ceiling(total / (double)pageSize));
    }
}

/// <summary>Moves bookers, room guests, holds, waitlist entries, lost demand and group organisers to the surviving profile.</summary>
internal sealed class ReservationsMergeParticipant(IPmsDbContext db) : IGuestMergeParticipant
{
    public string Name => "Reservations";

    public async Task<int> MoveAsync(Guid fromGuestId, Guid toGuestId, CancellationToken cancellationToken)
    {
        var moved = 0;
        foreach (var r in await db.Reservations.Where(r => r.BookerGuestId == fromGuestId).ToListAsync(cancellationToken))
        {
            r.ReassignBooker(fromGuestId, toGuestId);
            moved++;
        }
        var rooms = await db.ReservationRooms.Include(r => r.Guests).Where(r => r.Guests.Any(g => g.GuestId == fromGuestId)).ToListAsync(cancellationToken);
        foreach (var room in rooms) moved += room.ReplaceGuest(fromGuestId, toGuestId);
        foreach (var h in await db.InventoryHolds.Where(x => x.GuestId == fromGuestId).ToListAsync(cancellationToken)) { h.ReplaceGuest(fromGuestId, toGuestId); moved++; }
        foreach (var w in await db.WaitlistEntries.Where(x => x.GuestId == fromGuestId).ToListAsync(cancellationToken)) { w.ReplaceGuest(fromGuestId, toGuestId); moved++; }
        foreach (var l in await db.LostDemand.Where(x => x.GuestId == fromGuestId).ToListAsync(cancellationToken)) { l.ReplaceGuest(fromGuestId, toGuestId); moved++; }
        foreach (var g in await db.Groups.Where(x => x.OrganiserGuestId == fromGuestId).ToListAsync(cancellationToken)) { g.ReplaceOrganiser(fromGuestId, toGuestId); moved++; }
        return moved;
    }
}
