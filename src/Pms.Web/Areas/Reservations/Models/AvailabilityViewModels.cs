using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Rates;
using Pms.Contracts.Reservations;

namespace Pms.Web.Areas.Reservations.Models;

// Availability calendar: room types by night (grid), or the whole house on a month page. Counts, prices and restrictions come from the API;
// this only decides how they look.

/// <summary>The query string. Every link and the filter form keep all of it.</summary>
public sealed class AvailabilityPageQuery
{
    public const int DefaultDays = 14;
    public const string NoRates = "none";

    public DateOnly? From { get; set; }
    public int Days { get; set; } = DefaultDays;
    public string? View { get; set; }
    public Guid? ChannelId { get; set; }
    public Guid? RoomTypeId { get; set; }
    /// <summary>A rate plan id, "none" to hide prices, or empty for the first plan.</summary>
    public string? Rates { get; set; }

    public bool IsMonth => string.Equals(View, "month", StringComparison.OrdinalIgnoreCase);
}

/// <summary>How full a night is. Each level also shows as a number, a fill line or a word, never as colour alone.</summary>
public enum AvailabilityLevel { Open, Filling, Few, Full, Over }

public sealed record AvailabilityRestrictions(int? MinStay, int? MaxStay, bool ClosedToArrival, bool ClosedToDeparture, bool StopSell)
{
    public static readonly AvailabilityRestrictions None = new(null, null, false, false, false);

    public IReadOnlyList<(string Short, string Long)> Flags { get; } =
    [
        .. StopSell ? [("Stop", "stop sell")] : Array.Empty<(string, string)>(),
        .. ClosedToArrival ? [("CTA", "closed to arrival")] : Array.Empty<(string, string)>(),
        .. ClosedToDeparture ? [("CTD", "closed to departure")] : Array.Empty<(string, string)>(),
        .. MinStay is > 1 ? [($"Min {MinStay}", $"at least {MinStay} nights")] : Array.Empty<(string, string)>(),
        .. MaxStay is not null ? [($"Max {MaxStay}", $"at most {MaxStay} nights")] : Array.Empty<(string, string)>(),
    ];
}

public sealed record AvailabilityCellViewModel(DateOnly Date, int Physical, int Available, int Sellable, int Sold, int Held, int Blocked, int Allocated, int OutOfOrder,
    decimal? Price, string Currency, AvailabilityRestrictions Restrictions)
{
    public AvailabilityLevel Level => AvailabilityLook.Of(Sellable, Physical - OutOfOrder);
    public int TakenPercent => AvailabilityLook.Taken(Sellable, Physical - OutOfOrder);
    public string? PriceText => Price is { } p ? AvailabilityLook.Price(p) : null;

    public string Tooltip => string.Join("\n", new[]
    {
        $"{ResFormat.Short(Date)}: {AvailabilityLook.Left(Sellable)}{(Sellable == Available ? "" : $" here, {Available} in general")}",
        $"{Physical} rooms − {Sold} sold − {Held} held − {Blocked} in group blocks − {Allocated} in channel allocations − {OutOfOrder} out of order",
        Price is { } p ? $"{ResFormat.Money(p, Currency)} a night before taxes" : null,
        Restrictions.Flags.Count > 0 ? "Restrictions: " + string.Join(", ", Restrictions.Flags.Select(f => f.Long)) : null,
    }.Where(s => s is not null));
}

/// <summary>One line of a room type's breakdown, e.g. Sold.</summary>
public sealed record AvailabilityDetailRow(string Label, IReadOnlyList<int> Values);

public sealed record AvailabilityRowViewModel(Guid RoomTypeId, string Code, string Name, int Physical, IReadOnlyList<AvailabilityCellViewModel> Cells)
{
    public IReadOnlyList<AvailabilityDetailRow> Details =>
    [
        new("Sold", Cells.Select(c => c.Sold).ToList()),
        new("Held", Cells.Select(c => c.Held).ToList()),
        new("Group blocks", Cells.Select(c => c.Blocked).ToList()),
        new("Channel allocations", Cells.Select(c => c.Allocated).ToList()),
        new("Out of order", Cells.Select(c => c.OutOfOrder).ToList()),
    ];
}

/// <summary>All room types shown, on one night.</summary>
public sealed record AvailabilityDayViewModel(DateOnly Date, int Left, int Rooms, decimal Occupancy, bool IsToday, bool IsPast, int ShortTypes, string? FromPrice)
{
    public bool IsWeekend => Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    public string Weekday => Date.ToString("ddd", CultureInfo.InvariantCulture);
    public string Month => Date.ToString("MMM", CultureInfo.InvariantCulture);
    public string OccupancyText => Occupancy.ToString("0", CultureInfo.InvariantCulture) + "%";
    public AvailabilityLevel Level => AvailabilityLook.Of(Left, Rooms);
}

public static class AvailabilityLook
{
    /// <summary>Few: the last room, or a quarter of the usable rooms or less. Filling: half or less.</summary>
    public static AvailabilityLevel Of(int left, int usable) =>
        left < 0 ? AvailabilityLevel.Over
        : left == 0 ? AvailabilityLevel.Full
        : left * 4 <= usable || (left == 1 && usable > 1) ? AvailabilityLevel.Few
        : left * 2 <= usable ? AvailabilityLevel.Filling
        : AvailabilityLevel.Open;

    public static int Taken(int left, int usable) => usable <= 0 ? 100 : Math.Clamp((usable - left) * 100 / usable, 0, 100);
    public static string Css(AvailabilityLevel l) => "is-" + l.ToString().ToLowerInvariant();
    public static string Left(int n) => n < 0 ? $"{-n} overbooked" : n == 0 ? "full" : $"{n} left";
    public static string Price(decimal p) => p.ToString(p == decimal.Truncate(p) ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture);
}

public sealed class AvailabilityViewModel
{
    public static readonly int[] Ranges = [7, 14, 30];

    public required AvailabilityPageQuery Query { get; init; }
    public required DateOnly From { get; init; }
    public required DateOnly BusinessDate { get; init; }
    public required int Days { get; init; }
    public required bool IsMonth { get; init; }
    public required IReadOnlyList<AvailabilityDayViewModel> Dates { get; init; }
    public required IReadOnlyList<AvailabilityRowViewModel> Rows { get; init; }
    public required IReadOnlyList<SelectListItem> ChannelOptions { get; init; }
    public required IReadOnlyList<SelectListItem> RoomTypeOptions { get; init; }
    public required IReadOnlyList<SelectListItem> RateOptions { get; init; }
    public string? PlanCode { get; init; }
    public string Currency { get; init; } = "";
    public bool CanCreate { get; init; }
    public bool CanHold { get; init; }

    public DateOnly Previous => IsMonth ? From.AddMonths(-1) : From.AddDays(-Days);
    public DateOnly Next => IsMonth ? From.AddMonths(1) : From.AddDays(Days);
    /// <summary>Where the day views open: from the current month, on the business date rather than the 1st.</summary>
    public DateOnly GridFrom => IsMonth && BusinessDate.Year == From.Year && BusinessDate.Month == From.Month ? BusinessDate : From;
    public bool CanSelect => CanCreate || CanHold;
    public string RangeText => IsMonth ? From.ToString("MMMM yyyy", CultureInfo.InvariantCulture) : $"{ResFormat.Date(Dates[0].Date)} – {ResFormat.Date(Dates[^1].Date)}";
    /// <summary>Blank cells before the 1st on a page that starts on Monday.</summary>
    public int LeadingBlanks => ((int)From.DayOfWeek + 6) % 7;

    public object Route(DateOnly? from, int days, bool month) => new
    {
        from = from is { } f ? ResFormat.Iso(f) : null, days, view = month ? "month" : "grid",
        channelId = Query.ChannelId, roomTypeId = Query.RoomTypeId, rates = Query.Rates,
    };

    public static AvailabilityViewModel Create(AvailabilityResponse r, RateCalendarResponse? rates, AvailabilityPageQuery query, IReadOnlyList<SelectListItem> channels,
        IReadOnlyList<SelectListItem> roomTypes, IReadOnlyList<SelectListItem> plans, bool canCreate, bool canHold)
    {
        var prices = rates?.Rows.SelectMany(x => x.Cells.Select(c => (x.RoomTypeId, Cell: c))).ToDictionary(x => (x.RoomTypeId, x.Cell.Date), x => x.Cell) ?? [];
        var currency = rates?.CurrencyCode ?? "";
        var rows = r.RoomTypes.Select(t => new AvailabilityRowViewModel(t.RoomTypeId, t.Code, t.Name, t.Physical, t.Days.Select(d =>
        {
            var p = prices.GetValueOrDefault((t.RoomTypeId, d.Date));
            return new AvailabilityCellViewModel(d.Date, t.Physical, d.Available, d.Sellable, d.Sold, d.Held, d.Blocked, d.Allocated, d.OutOfOrder, p?.Price, currency,
                p is null ? AvailabilityRestrictions.None : new AvailabilityRestrictions(p.MinStay, p.MaxStay, p.ClosedToArrival, p.ClosedToDeparture, p.StopSell));
        }).ToList())).ToList();

        var dates = Enumerable.Range(0, r.To.DayNumber - r.From.DayNumber + 1).Select(i =>
        {
            var date = r.From.AddDays(i);
            var cells = rows.Select(x => x.Cells[i]).ToList();
            var from = cells.Where(c => c.Sellable > 0 && !c.Restrictions.StopSell).Min(c => c.Price);
            // An overbooked type does not take rooms away from the others, so it counts as none left.
            return new AvailabilityDayViewModel(date, cells.Sum(c => Math.Max(0, c.Sellable)), cells.Sum(c => c.Physical - c.OutOfOrder), r.Occupancy.GetValueOrDefault(date),
                date == r.BusinessDate, date < r.BusinessDate, cells.Count(c => c.Sellable < 0), from is { } p ? AvailabilityLook.Price(p) : null);
        }).ToList();

        return new AvailabilityViewModel
        {
            Query = query, From = r.From, BusinessDate = r.BusinessDate, Days = query.Days, IsMonth = query.IsMonth, Dates = dates, Rows = rows,
            ChannelOptions = channels, RoomTypeOptions = roomTypes, RateOptions = plans, PlanCode = rates?.RatePlanCode, Currency = currency,
            CanCreate = canCreate, CanHold = canHold,
        };
    }
}
