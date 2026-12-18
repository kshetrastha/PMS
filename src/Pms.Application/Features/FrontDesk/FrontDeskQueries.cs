using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.FrontDesk;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>Projection the front desk lists filter, sort and page in the database.</summary>
public sealed class DeskListRow
{
    public Guid Id { get; init; }
    public string ConfirmationNumber { get; init; } = "";
    public R.ReservationStatus Status { get; init; }
    public Guid GuestId { get; init; }
    public string GuestName { get; init; } = "";
    public int VipLevel { get; init; }
    public string? Company { get; init; }
    public Guid? GroupId { get; init; }
    public string? GroupCode { get; init; }
    public DateOnly Arrival { get; init; }
    public DateOnly Departure { get; init; }
    public bool Unassigned { get; init; }
    public decimal Balance { get; init; }
    public string CurrencyCode { get; init; } = "";
    public R.GuaranteeType Guarantee { get; init; }
    public TimeOnly? Eta { get; init; }
    public decimal? Penalty { get; init; }
}

public sealed record GetFrontDeskListQuery : PagedQuery, IRequest<PagedResponse<FrontDeskRow>>, IRequirePermission
{
    public FrontDeskListKind Kind { get; init; }
    public DateOnly? Date { get; init; }
    public bool? Unassigned { get; init; }
    public bool? Vip { get; init; }
    public Guid? GroupId { get; init; }
    public bool? Pending { get; init; }
    public string RequiredPermission => Permissions.FrontDesk.Read;

    public static readonly SortMap<DeskListRow> Sorts = new("arrival",
        SortMap<DeskListRow>.Key("arrival", r => r.Arrival).Then(r => r.GuestName),
        SortMap<DeskListRow>.Key("departure", r => r.Departure).Then(r => r.GuestName),
        SortMap<DeskListRow>.Key("guest", r => r.GuestName).Then(r => r.ConfirmationNumber),
        SortMap<DeskListRow>.Key("number", r => r.ConfirmationNumber),
        SortMap<DeskListRow>.Key("vip", r => r.VipLevel).Then(r => r.GuestName),
        SortMap<DeskListRow>.Key("eta", r => r.Eta).Then(r => r.GuestName),
        SortMap<DeskListRow>.Key("balance", r => r.Balance).Then(r => r.GuestName));
}

internal sealed class FrontDeskLists(IPmsDbContext db)
{
    public IQueryable<DeskListRow> Rows() =>
        from r in db.Reservations.AsNoTracking()
        let g = db.Guests.FirstOrDefault(x => x.Id == r.BookerGuestId)
        select new DeskListRow
        {
            Id = r.Id, ConfirmationNumber = r.ConfirmationNumber, Status = r.Status, GuestId = r.BookerGuestId,
            GuestName = g == null ? "" : g.LastName + ", " + g.FirstName, VipLevel = g == null ? 0 : g.VipLevel,
            Company = db.CompanyProfiles.Where(c => c.Id == r.CompanyId).Select(c => c.Name).FirstOrDefault(),
            GroupId = r.GroupId, GroupCode = db.Groups.Where(x => x.Id == r.GroupId).Select(x => x.Code).FirstOrDefault(),
            Arrival = r.Arrival, Departure = r.Departure,
            Unassigned = db.ReservationRooms.Any(l => l.ReservationId == r.Id && !l.IsCancelled && l.AssignedRoomId == null),
            Balance = db.FolioEntries.Where(e => db.Folios.Any(f => f.Id == e.FolioId && f.ReservationId == r.Id)).Sum(e => (decimal?)(e.Debit - e.Credit)) ?? 0m,
            CurrencyCode = r.CurrencyCode, Guarantee = r.Guarantee, Eta = r.Eta, Penalty = r.PenaltyAmount,
        };

    public static IQueryable<DeskListRow> OfKind(IQueryable<DeskListRow> rows, FrontDeskListKind kind, DateOnly date, bool? pending) => kind switch
    {
        FrontDeskListKind.Arrivals => rows.Where(r => r.Arrival == date && (r.Status == R.ReservationStatus.Confirmed || r.Status == R.ReservationStatus.CheckedIn)),
        FrontDeskListKind.InHouse => rows.Where(r => r.Status == R.ReservationStatus.CheckedIn),
        FrontDeskListKind.Departures => rows.Where(r => (r.Status == R.ReservationStatus.CheckedIn && r.Departure <= date)
                                                        || (r.Status == R.ReservationStatus.CheckedOut && r.Departure == date)),
        _ => pending switch
        {
            true => rows.Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival <= date),
            false => rows.Where(r => r.Status == R.ReservationStatus.NoShow && r.Departure > date),
            null => rows.Where(r => (r.Status == R.ReservationStatus.Confirmed && r.Arrival <= date) || (r.Status == R.ReservationStatus.NoShow && r.Departure > date)),
        },
    };

    /// <summary>Completes the rows of one page with their rooms (a handful of queries for at most a page).</summary>
    public async Task<List<FrontDeskRow>> CompleteAsync(IReadOnlyList<DeskListRow> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var lines = await db.ReservationRooms.AsNoTracking().Where(l => ids.Contains(l.ReservationId) && !l.IsCancelled)
            .OrderBy(l => l.LineNumber).Select(l => new { l.ReservationId, l.RoomTypeId, l.AssignedRoomId }).ToListAsync(ct);
        var typeIds = lines.Select(l => l.RoomTypeId).Distinct().ToList();
        var roomIds = lines.Where(l => l.AssignedRoomId != null).Select(l => l.AssignedRoomId!.Value).Distinct().ToList();
        var types = await db.RoomTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        var rooms = await db.Rooms.AsNoTracking().Where(r => roomIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.RoomNumber, ct);
        return rows.Select(r =>
        {
            var mine = lines.Where(l => l.ReservationId == r.Id).ToList();
            var numbers = mine.Where(l => l.AssignedRoomId != null).Select(l => rooms.GetValueOrDefault(l.AssignedRoomId!.Value, "?")).ToList();
            return new FrontDeskRow(r.Id, r.ConfirmationNumber, r.Status.Map<ReservationStatus>(), r.GuestId, r.GuestName, r.VipLevel, r.Company, r.GroupCode,
                r.Arrival, r.Departure, r.Departure.DayNumber - r.Arrival.DayNumber, mine.Count,
                string.Join(", ", mine.GroupBy(l => l.RoomTypeId).Select(g => g.Count() > 1 ? $"{g.Count()}× {types.GetValueOrDefault(g.Key, "?")}" : types.GetValueOrDefault(g.Key, "?"))),
                numbers.Count == 0 ? null : string.Join(", ", numbers), !r.Unassigned, r.Balance, r.CurrencyCode, r.Guarantee.Map<GuaranteeType>(), r.Eta, r.Penalty);
        }).ToList();
    }
}

internal sealed class GetFrontDeskListQueryHandler(FrontDeskLists lists, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<GetFrontDeskListQuery, PagedResponse<FrontDeskRow>>
{
    public async Task<PagedResponse<FrontDeskRow>> Handle(GetFrontDeskListQuery request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var date = request.Date ?? await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var rows = FrontDeskLists.OfKind(lists.Rows(), request.Kind, date, request.Pending);
        if (request.Unassigned == true) rows = rows.Where(r => r.Unassigned);
        if (request.Vip == true) rows = rows.Where(r => r.VipLevel > 0);
        if (request.GroupId is { } gid) rows = rows.Where(r => r.GroupId == gid);
        if (request.Term is { } term)
        {
            var lower = term.ToLower();
            rows = rows.Where(r => r.ConfirmationNumber.ToLower().Contains(lower) || r.GuestName.ToLower().Contains(lower)
                                   || (r.Company != null && r.Company.ToLower().Contains(lower)) || (r.GroupCode != null && r.GroupCode.ToLower().Contains(lower)));
        }
        var page = await GetFrontDeskListQuery.Sorts.Apply(rows, request).ToPagedResultAsync(request, cancellationToken);
        var items = await lists.CompleteAsync(page.Items, cancellationToken);
        return new PagedResponse<FrontDeskRow>(items, page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

// ---------- Dashboard ----------

public sealed record GetFrontDeskDashboardQuery : IRequest<FrontDeskDashboard>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.Read;
}

internal sealed class GetFrontDeskDashboardQueryHandler(
    IPmsDbContext db, FrontDeskLists lists, DeskRooms deskRooms, ICurrentUser user, IBusinessDateProvider businessDates, IDateTimeProvider clock)
    : IRequestHandler<GetFrontDeskDashboardQuery, FrontDeskDashboard>
{
    public async Task<FrontDeskDashboard> Handle(GetFrontDeskDashboardQuery request, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var propertyId = user.RequireProperty();
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var date = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var res = db.Reservations.AsNoTracking();

        var arrivals = res.Where(r => r.Arrival == date);
        var expected = await arrivals.CountAsync(r => r.Status == R.ReservationStatus.Confirmed || r.Status == R.ReservationStatus.CheckedIn, ct);
        var checkedIn = await arrivals.CountAsync(r => r.Status == R.ReservationStatus.CheckedIn, ct);
        var unassigned = await arrivals.CountAsync(r => r.Status == R.ReservationStatus.Confirmed
                                                      && db.ReservationRooms.Any(l => l.ReservationId == r.Id && !l.IsCancelled && l.AssignedRoomId == null), ct);
        var inHouse = await res.CountAsync(r => r.Status == R.ReservationStatus.CheckedIn, ct);
        var departuresDue = await res.CountAsync(r => r.Status == R.ReservationStatus.CheckedIn && r.Departure <= date, ct);
        var checkedOut = await res.CountAsync(r => r.Status == R.ReservationStatus.CheckedOut && r.Departure == date, ct);

        var confirmedDue = await res.Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival <= date).Select(r => r.Arrival).ToListAsync(ct);
        var zone = PropertyClock.Zone(property);
        var pending = confirmedDue.Count(a => !NoShowRules.IsPast(a, property.NoShowCutoffTime, property.CheckInTime, zone, clock.UtcNow));
        var noShowsToday = await res.CountAsync(r => r.Status == R.ReservationStatus.NoShow && r.Arrival >= date.AddDays(-1) && r.Arrival <= date, ct);

        var rooms = await deskRooms.LoadAsync(date, date, ct);
        var notReady = rooms.Where(r => !r.Occupied && !r.OutOfOrder && !r.Ready).OrderBy(r => r.Room.RoomNumber, RoomNumberComparer.Instance).ToList();

        var threshold = property.BalanceAlertThreshold;
        var high = lists.Rows().Where(r => r.Status == R.ReservationStatus.CheckedIn && r.Balance > threshold);
        var highCount = await high.CountAsync(ct);
        var highRows = await lists.CompleteAsync(await high.OrderByDescending(r => r.Balance).Take(10).ToListAsync(ct), ct);

        return new FrontDeskDashboard(date, property.CurrencyCode, expected, checkedIn, unassigned, inHouse, departuresDue, checkedOut, notReady.Count,
            rooms.Count(r => r.OutOfOrder), highCount, threshold, pending, noShowsToday,
            notReady.Take(20).Select(Map).ToList(), highRows);
    }

    internal static RoomStateDto Map(DeskRoom d) => new(d.Room.Id, d.Room.RoomNumber, d.Room.Floor, d.TypeCode,
        d.Room.HousekeepingState.Map<HousekeepingState>(), d.Occupied, d.OutOfOrder, d.OutOfService, d.StatusReason);
}
