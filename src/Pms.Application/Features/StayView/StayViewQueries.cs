using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Housekeeping;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Security;
using Pms.Contracts.StayView;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using Pms.Domain.Guests;
using Pms.Domain.Rates;
using Pms.Domain.Rooms;
using H = Pms.Domain.Housekeeping;
using R = Pms.Domain.Reservations;
using W = Pms.Contracts.Reservations;

namespace Pms.Application.Features.StayView;

// ---------- Grid ----------

public sealed record GetStayViewQuery(StayViewQuery Data) : IRequest<StayViewResponse>, IRequirePermission
{
    public static readonly int[] AllowedDays = [7, 15, 30];
    public string RequiredPermission => Permissions.StayView.Read;
}

internal sealed class GetStayViewQueryValidator : AbstractValidator<GetStayViewQuery>
{
    public GetStayViewQueryValidator()
    {
        RuleFor(x => x.Data.Days).Must(d => GetStayViewQuery.AllowedDays.Contains(d)).WithMessage("Show 7, 15 or 30 days.")
            .OverridePropertyName(nameof(StayViewQuery.Days));
        RuleFor(x => x.Data.From).InclusiveBetween(new DateOnly(2000, 1, 1), new DateOnly(2100, 1, 1)).When(x => x.Data.From is not null)
            .OverridePropertyName(nameof(StayViewQuery.From));
        RuleFor(x => x.Data.Status).IsInEnum().OverridePropertyName(nameof(StayViewQuery.Status));
    }
}

/// <summary>A stretch of nights one stay spends in one room.</summary>
public sealed record RoomStretch(Guid RoomId, DateOnly From, DateOnly To, bool IsCurrent);

public static class StayStretches
{
    /// <summary>
    /// Splits a stay into the rooms it has been in: each move ends one stretch and starts the next. Moves on one business date leave a
    /// zero-night stretch, which is dropped.
    /// </summary>
    public static IReadOnlyList<RoomStretch> Of(Guid currentRoom, DateOnly arrival, DateOnly to, IEnumerable<(DateOnly On, Guid FromRoom)> moves)
    {
        var result = new List<RoomStretch>();
        var start = arrival;
        foreach (var (on, room) in moves)
        {
            if (on > start) result.Add(new RoomStretch(room, start, on, false));
            if (on > start) start = on;
        }
        result.Add(new RoomStretch(currentRoom, start, to > start ? to : start.AddDays(1), true));
        return result;
    }
}

internal sealed class GetStayViewQueryHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions, IBusinessDateProvider businessDates,
    IAvailabilityService availability, StayMoneyReader money) : IRequestHandler<GetStayViewQuery, StayViewResponse>
{
    public async Task<StayViewResponse> Handle(GetStayViewQuery request, CancellationToken ct)
    {
        var q = request.Data;
        var propertyId = user.RequireProperty();
        var bd = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var from = q.From ?? bd.AddDays(-1);
        var to = from.AddDays(q.Days);
        var full = await permissions.HasPermissionAsync(Permissions.Reservations.Read, ct);
        var property = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId).Select(p => new { p.CurrencyCode, p.TimeZoneId }).SingleAsync(ct);
        var zone = LocalTime.Zone(property.TimeZoneId);

        var types = await db.RoomTypes.AsNoTracking().OrderBy(t => t.SortOrder).ThenBy(t => t.Code).Select(t => new { t.Id, t.Code, t.Name, t.IsActive }).ToListAsync(ct);
        var allRooms = await db.Rooms.AsNoTracking().Where(r => r.IsActive).Select(r => new { r.Id, r.RoomNumber, r.Floor, r.RoomTypeId, r.HousekeepingState }).ToListAsync(ct);
        var rooms = allRooms.Where(r => (q.RoomTypeId is null || r.RoomTypeId == q.RoomTypeId) && (q.Floor is null || r.Floor == q.Floor)).ToList();
        var roomIds = rooms.Select(r => r.Id).ToHashSet();

        // An overdue guest (in house past the departure date) still holds the room, so "departs after from" is not enough.
        var first = from; // "from" is a keyword inside a query expression
        var stays = await (from l in db.ReservationRooms.AsNoTracking()
                           join r in db.Reservations.AsNoTracking() on l.ReservationId equals r.Id
                           where !l.IsCancelled && l.AssignedRoomId != null && r.Arrival < to
                                 && (r.Status == R.ReservationStatus.Confirmed || r.Status == R.ReservationStatus.CheckedIn || r.Status == R.ReservationStatus.CheckedOut)
                                 && (r.Departure > first || (r.Status == R.ReservationStatus.CheckedIn && bd >= first))
                           select new
                           {
                               LineId = l.Id, Room = l.AssignedRoomId!.Value, r.Id, r.ConfirmationNumber, r.Status, r.Arrival, r.Departure, l.Adults, l.Children,
                               r.SourceOfBusinessId, r.Version,
                               GuestId = l.Guests.Where(g => g.IsPrimary).Select(g => (Guid?)g.GuestId).FirstOrDefault() ?? r.BookerGuestId,
                               Source = db.SourcesOfBusiness.Where(s => s.Id == r.SourceOfBusinessId).Select(s => s.Name).FirstOrDefault(),
                               Group = db.Groups.Where(g => g.Id == r.GroupId).Select(g => g.Code).FirstOrDefault(),
                               Comp = db.RatePlans.Any(p => p.Id == l.RatePlanId && p.RoomUse == RoomUse.Complimentary),
                           }).ToListAsync(ct);
        var reservationIds = stays.Select(s => s.Id).Distinct().ToList();
        var guestIds = stays.Select(s => s.GuestId).Distinct().ToList();
        var guests = await db.Guests.AsNoTracking().Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => (g.FirstName + " " + g.LastName).Trim(), ct);
        var moves = (await db.StayChanges.AsNoTracking()
                .Where(c => reservationIds.Contains(c.ReservationId) && c.Kind == H.StayChangeKind.Move && c.LineId != null && c.FromRoomId != null)
                .OrderBy(c => c.AtUtc).Select(c => new { LineId = c.LineId!.Value, c.BusinessDate, Room = c.FromRoomId!.Value }).ToListAsync(ct))
            .ToLookup(c => c.LineId, c => (c.BusinessDate, c.Room));
        // A guest who left early no longer holds the nights after that.
        var left = (await db.CheckOutRecords.AsNoTracking().Where(c => reservationIds.Contains(c.ReservationId))
                .Select(c => new { c.ReservationId, c.CheckedOutAtUtc }).ToListAsync(ct))
            .GroupBy(c => c.ReservationId).ToDictionary(g => g.Key, g => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(g.Max(c => c.CheckedOutAtUtc), zone)));
        var balances = full && reservationIds.Count > 0 ? await money.BalancesAsync(reservationIds, ct) : [];

        var bars = new Dictionary<Guid, List<StayBarDto>>();
        void Add(Guid room, StayBarDto bar)
        {
            if (!roomIds.Contains(room) || bar.From >= to || bar.To <= from) return;
            if (!bars.TryGetValue(room, out var list)) bars[room] = list = [];
            list.Add(bar);
        }

        foreach (var s in stays)
        {
            var end = s.Departure;
            if (s.Status == R.ReservationStatus.CheckedIn && end < bd) end = bd;
            if (s.Status == R.ReservationStatus.CheckedOut && left.TryGetValue(s.Id, out var out_) && out_ < end) end = out_ > s.Arrival ? out_ : s.Arrival.AddDays(1);
            var matches = (q.Status is not { } st || s.Status == st.Map<R.ReservationStatus>())
                          && (!full || q.SourceOfBusinessId is null || s.SourceOfBusinessId == q.SourceOfBusinessId);
            foreach (var part in StayStretches.Of(s.Room, s.Arrival, end, moves[s.LineId]))
            {
                var bar = new StayBarDto(StayBarKind.Stay, s.Id, s.LineId, guests.GetValueOrDefault(s.GuestId, "?"), part.From, part.To, part.IsCurrent, matches,
                    s.Status.Map<W.ReservationStatus>(), s.Arrival, s.Departure, s.Adults, s.Children, Complimentary: full && s.Comp,
                    Overdue: s.Status == R.ReservationStatus.CheckedIn && s.Departure < bd);
                Add(part.RoomId, full
                    ? bar with { ConfirmationNumber = s.ConfirmationNumber, Source = s.Source, GroupCode = s.Group, Balance = balances.GetValueOrDefault(s.Id), Version = s.Version }
                    : bar);
            }
        }

        var last = to.AddDays(-1);
        foreach (var p in await db.RoomStatusPeriods.AsNoTracking()
                     .Where(p => p.Status == RoomOperationalStatus.OutOfOrder && !p.IsCancelled && p.StartDate <= last && p.EndDate >= from)
                     .Select(p => new { p.Id, p.RoomId, p.StartDate, p.EndDate, p.Reason }).ToListAsync(ct))
            Add(p.RoomId, new StayBarDto(StayBarKind.Block, p.Id, null, p.Reason, p.StartDate, p.EndDate.AddDays(1), true, q.Status is null && q.SourceOfBusinessId is null));

        var tasks = await db.HousekeepingTasks.AsNoTracking()
            .Where(t => t.BusinessDate == bd && (t.Status == H.HousekeepingTaskStatus.InProgress || t.Status == H.HousekeepingTaskStatus.DoNotDisturb))
            .Select(t => new { t.RoomId, t.Status }).ToListAsync(ct);
        var cleaning = tasks.Where(t => t.Status == H.HousekeepingTaskStatus.InProgress).Select(t => t.RoomId).ToHashSet();
        var dnd = tasks.Where(t => t.Status == H.HousekeepingTaskStatus.DoNotDisturb).Select(t => t.RoomId).ToHashSet();
        var occupied = (await db.ReservationRooms.Where(l => !l.IsCancelled && l.AssignedRoomId != null
                && db.Reservations.Any(r => r.Id == l.ReservationId && r.Status == R.ReservationStatus.CheckedIn)).Select(l => l.AssignedRoomId!.Value).ToListAsync(ct)).ToHashSet();

        var shown = types.Where(t => rooms.Any(r => r.RoomTypeId == t.Id)).ToList();
        var calc = shown.Count == 0 ? null : await availability.LoadAsync(propertyId, from, last, shown.Select(t => t.Id).ToList(), null, ct);
        var groups = shown.Select(t => new StayRoomTypeDto(t.Id, t.Code, t.Name,
            Enumerable.Range(0, q.Days).Select(i => calc!.Day(t.Id, from.AddDays(i)).Available).ToList(),
            rooms.Where(r => r.RoomTypeId == t.Id).OrderBy(r => r.RoomNumber, RoomNumberComparer.Instance).Select(r => new StayRoomRow(r.Id, r.RoomNumber, r.Floor,
                cleaning.Contains(r.Id) ? RoomCleaning.Cleaning : Enum.Parse<RoomCleaning>(r.HousekeepingState.ToString()),
                occupied.Contains(r.Id), dnd.Contains(r.Id),
                bars.TryGetValue(r.Id, out var list) ? list.OrderBy(b => b.From).ThenBy(b => b.To).ToList() : [])).ToList())).ToList();

        return new StayViewResponse(bd, from, to, property.CurrencyCode, full, full ? await Unassigned.Lines(db, from, to).CountAsync(ct) : 0, groups,
            allRooms.Select(r => r.Floor).Distinct().Order().ToList(),
            types.Where(t => t.IsActive).Select(t => new StayOption(t.Id, $"{t.Code} – {t.Name}")).ToList(),
            full ? await db.SourcesOfBusiness.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ThenBy(s => s.Name)
                .Select(s => new StayOption(s.Id, s.Name)).ToListAsync(ct) : []);
    }
}

// ---------- Unassigned ----------

internal static class Unassigned
{
    /// <summary>Confirmed lines without a room whose stay touches [from, to).</summary>
    public static IQueryable<R.ReservationRoom> Lines(IPmsDbContext db, DateOnly from, DateOnly to) =>
        db.ReservationRooms.AsNoTracking().Where(l => !l.IsCancelled && l.AssignedRoomId == null
            && db.Reservations.Any(r => r.Id == l.ReservationId && r.Status == R.ReservationStatus.Confirmed && r.Arrival < to && r.Departure > from));
}

/// <param name="To">Exclusive.</param>
public sealed record GetUnassignedStaysQuery(DateOnly From, DateOnly To) : IRequest<UnassignedStaysResponse>, IRequirePermission
{
    public const int MaxRows = 200;
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetUnassignedStaysQueryValidator : AbstractValidator<GetUnassignedStaysQuery>
{
    public GetUnassignedStaysQueryValidator() =>
        RuleFor(x => x.To).GreaterThan(x => x.From).Must((x, to) => to.DayNumber - x.From.DayNumber <= 92).WithMessage("Ask for at most 92 days.");
}

internal sealed class GetUnassignedStaysQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetUnassignedStaysQuery, UnassignedStaysResponse>
{
    public async Task<UnassignedStaysResponse> Handle(GetUnassignedStaysQuery request, CancellationToken ct)
    {
        user.RequireProperty();
        var lines = Unassigned.Lines(db, request.From, request.To);
        var items = await (from l in lines
                           join r in db.Reservations.AsNoTracking() on l.ReservationId equals r.Id
                           join t in db.RoomTypes.AsNoTracking() on l.RoomTypeId equals t.Id
                           join g in db.Guests.AsNoTracking() on r.BookerGuestId equals g.Id
                           orderby r.Arrival, r.ConfirmationNumber, l.LineNumber
                           select new UnassignedStay(r.Id, l.Id, r.ConfirmationNumber, g.FirstName + " " + g.LastName, t.Id, t.Code, r.Arrival, r.Departure,
                               l.Adults, l.Children, db.SourcesOfBusiness.Where(s => s.Id == r.SourceOfBusinessId).Select(s => s.Name).FirstOrDefault(), r.Version))
            .Take(GetUnassignedStaysQuery.MaxRows).ToListAsync(ct);
        return new UnassignedStaysResponse(await lines.CountAsync(ct), items);
    }
}

// ---------- Search ----------

public sealed record SearchStaysQuery(string? Term) : IRequest<IReadOnlyList<StaySearchResult>>, IRequirePermission
{
    public const int MinLength = 2;
    public const int MaxRows = 20;
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class SearchStaysQueryValidator : AbstractValidator<SearchStaysQuery>
{
    public SearchStaysQueryValidator() => RuleFor(x => x.Term).NotEmpty().MinimumLength(SearchStaysQuery.MinLength).MaximumLength(100);
}

/// <summary>By guest name, phone or booking reference (ours or the channel's), every status; current and coming stays first.</summary>
internal sealed class SearchStaysQueryHandler(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<SearchStaysQuery, IReadOnlyList<StaySearchResult>>
{
    public async Task<IReadOnlyList<StaySearchResult>> Handle(SearchStaysQuery request, CancellationToken ct)
    {
        var bd = await businessDates.GetBusinessDateAsync(user.RequireProperty(), ct);
        var term = request.Term!.Trim();
        var name = GuestMatching.NameKey(term);
        var nameLike = SearchPatterns.Contains(name);
        var digits = new string(term.Where(char.IsAsciiDigit).ToArray());
        var phone = digits.Length > GuestMatching.PhoneDigits ? digits[^GuestMatching.PhoneDigits..] : digits;
        var phoneLike = SearchPatterns.Contains(phone);
        var byPhone = phone.Length >= 4;
        var reference = SearchPatterns.Contains(term.ToUpperInvariant());

        var guests = db.Guests.Where(g =>
            (name != "" && (EF.Functions.Like(g.FirstNameKey + " " + g.LastNameKey, nameLike) || EF.Functions.Like(g.LastNameKey + " " + g.FirstNameKey, nameLike)))
            || (byPhone && g.Phones.Any(p => EF.Functions.Like(p.NumberKey, phoneLike)))).Select(g => g.Id);
        var rows = await db.Reservations.AsNoTracking()
            .Where(r => EF.Functions.Like(r.ConfirmationNumber, reference)
                        || (r.ExternalReference != null && EF.Functions.Like(r.ExternalReference.ToUpper(), reference))
                        || guests.Contains(r.BookerGuestId) || r.Rooms.Any(l => l.Guests.Any(g => guests.Contains(g.GuestId))))
            .OrderBy(r => r.Departure < bd).ThenBy(r => r.Departure < bd ? bd.DayNumber - r.Departure.DayNumber : r.Arrival.DayNumber - bd.DayNumber)
            .ThenBy(r => r.ConfirmationNumber).Take(SearchStaysQuery.MaxRows)
            .Select(r => new
            {
                r.Id, r.ConfirmationNumber, r.Arrival, r.Departure, r.Status,
                Guest = db.Guests.Where(g => g.Id == r.BookerGuestId).Select(g => new
                {
                    Name = g.FirstName + " " + g.LastName, Phone = g.Phones.OrderByDescending(p => p.IsPrimary).Select(p => p.Number).FirstOrDefault(),
                }).First(),
                Rooms = db.Rooms.Where(x => r.Rooms.Any(l => !l.IsCancelled && l.AssignedRoomId == x.Id)).Select(x => x.RoomNumber).ToList(),
            }).ToListAsync(ct);
        return rows.Select(r => new StaySearchResult(r.Id, r.ConfirmationNumber, r.Guest.Name.Trim(), r.Guest.Phone, r.Arrival, r.Departure,
            r.Status.Map<W.ReservationStatus>(), r.Rooms.Count == 0 ? null : string.Join(", ", r.Rooms.Order(RoomNumberComparer.Instance)))).ToList();
    }
}

// ---------- One booking ----------

public sealed record GetStayDetailQuery(Guid ReservationId) : IRequest<StayDetailResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetStayDetailQueryHandler(IPmsDbContext db, ISender sender, ICurrentUser user, IBusinessDateProvider businessDates, StayMoneyReader money)
    : IRequestHandler<GetStayDetailQuery, StayDetailResponse>
{
    public async Task<StayDetailResponse> Handle(GetStayDetailQuery request, CancellationToken ct)
    {
        var bd = await businessDates.GetBusinessDateAsync(user.RequireProperty(), ct);
        var dto = await sender.Send(new GetReservationQuery(request.ReservationId), ct);
        var res = await ReservationLoader.LoadAsync(db, request.ReservationId, ct, tracking: false);
        var (total, services, payments, folios) = await money.DetailAsync(res, ct);
        var guest = await db.Guests.AsNoTracking().Where(g => g.Id == res.BookerGuestId)
            .Select(g => new { g.Email, Phone = g.Phones.OrderByDescending(p => p.IsPrimary).Select(p => p.Number).FirstOrDefault() }).SingleAsync(ct);
        return new StayDetailResponse(dto, bd, guest.Phone, guest.Email, total, services, payments, folios);
    }
}
