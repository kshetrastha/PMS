namespace Pms.Domain.Reservations;

/// <summary>Group block line with its pickup, as loaded for availability.</summary>
public sealed record BlockFact(Guid GroupId, Guid RoomTypeId, DateOnly Date, int Blocked, int Picked, bool Active);

/// <summary>Channel allocation line with its pickup, as loaded for availability.</summary>
public sealed record AllocationFact(Guid ChannelId, Guid RoomTypeId, DateOnly Date, int Allocated, int Picked, AllocationMode Mode, bool SetsAside);

/// <summary>Everything availability needs for a date range, loaded by the application layer (no I/O here).</summary>
public sealed class AvailabilityFacts
{
    public required IReadOnlyCollection<Guid> RoomTypes { get; init; }
    public required DateOnly From { get; init; }
    /// <summary>Last night (inclusive).</summary>
    public required DateOnly To { get; init; }
    public IReadOnlyDictionary<Guid, int> Physical { get; init; } = new Dictionary<Guid, int>();
    public IReadOnlyDictionary<(Guid RoomTypeId, DateOnly Date), int> OutOfOrder { get; init; } = new Dictionary<(Guid, DateOnly), int>();
    public IReadOnlyDictionary<(Guid RoomTypeId, DateOnly Date), int> Sold { get; init; } = new Dictionary<(Guid, DateOnly), int>();
    /// <summary>Rooms in live holds (active and not expired).</summary>
    public IReadOnlyDictionary<(Guid RoomTypeId, DateOnly Date), int> Held { get; init; } = new Dictionary<(Guid, DateOnly), int>();
    public IReadOnlyList<BlockFact> Blocks { get; init; } = [];
    public IReadOnlyList<AllocationFact> Allocations { get; init; } = [];
}

/// <summary>One room type on one night, with every term of the formula.</summary>
public sealed record DayAvailability(
    Guid RoomTypeId, DateOnly Date, int Physical, int OutOfOrder, int Sold, int Held, int BlockedRest, int AllocatedRest, int Available)
{
    /// <summary>Rooms that can actually be used (physical minus out of order).</summary>
    public int Usable => Physical - OutOfOrder;
}

/// <summary>Who is selling: a group can use its own block remainder, a channel its allocation (or is capped by it).</summary>
public sealed record SellContext(Guid? GroupId = null, Guid? ChannelId = null, bool ChannelFreeSell = false)
{
    public static readonly SellContext General = new();
}

/// <summary>
/// The availability formula (Phase 4 plan, section 2):
/// available = physical − outOfOrder − sold − held − Σ max(0, blocked − picked) − Σ max(0, hardAllocated − picked).
/// Picked rooms are already in sold, so nothing is counted twice.
/// </summary>
public sealed class AvailabilityCalculator(AvailabilityFacts facts)
{
    private readonly ILookup<(Guid, DateOnly), BlockFact> _blocks = facts.Blocks.Where(b => b.Active).ToLookup(b => (b.RoomTypeId, b.Date));
    private readonly ILookup<(Guid, DateOnly), AllocationFact> _allocations = facts.Allocations.ToLookup(a => (a.RoomTypeId, a.Date));

    public DayAvailability Day(Guid roomTypeId, DateOnly date)
    {
        var key = (roomTypeId, date);
        var physical = facts.Physical.GetValueOrDefault(roomTypeId);
        var ooo = facts.OutOfOrder.GetValueOrDefault(key);
        var sold = facts.Sold.GetValueOrDefault(key);
        var held = facts.Held.GetValueOrDefault(key);
        var blockRest = _blocks[key].Sum(b => Math.Max(0, b.Blocked - b.Picked));
        var allocRest = _allocations[key].Where(a => a.Mode == AllocationMode.Hard && a.SetsAside).Sum(a => Math.Max(0, a.Allocated - a.Picked));
        return new DayAvailability(roomTypeId, date, physical, ooo, sold, held, blockRest, allocRest,
            physical - ooo - sold - held - blockRest - allocRest);
    }

    /// <summary>What <paramref name="context"/> may sell of this type on this night (can be negative when overbooked).</summary>
    public int Sellable(Guid roomTypeId, DateOnly date, SellContext context)
    {
        var day = Day(roomTypeId, date);
        var sellable = day.Available;
        var key = (roomTypeId, date);

        if (context.GroupId is { } g)
            sellable += _blocks[key].Where(b => b.GroupId == g).Sum(b => Math.Max(0, b.Blocked - b.Picked));

        if (context.ChannelId is { } c)
        {
            var own = _allocations[key].Where(a => a.ChannelId == c).ToList();
            var hardRest = own.Where(a => a.Mode == AllocationMode.Hard && a.SetsAside).Sum(a => Math.Max(0, a.Allocated - a.Picked));
            sellable += hardRest;
            // A soft allocation caps the channel unless it is on free sell. No allocation row: no cap.
            var soft = own.Where(a => a.Mode == AllocationMode.Soft).ToList();
            if (!context.ChannelFreeSell && soft.Count > 0)
                sellable = Math.Min(sellable, soft.Sum(a => Math.Max(0, a.Allocated - a.Picked)));
        }
        return sellable;
    }

    /// <summary>Every night of the stay [arrival, departure) for one room type.</summary>
    public IReadOnlyList<DayAvailability> Stay(Guid roomTypeId, DateOnly arrival, DateOnly departure)
    {
        var days = new List<DayAvailability>(departure.DayNumber - arrival.DayNumber);
        for (var d = arrival; d < departure; d = d.AddDays(1)) days.Add(Day(roomTypeId, d));
        return days;
    }

    /// <summary>The fewest rooms <paramref name="context"/> can sell on any night of the stay.</summary>
    public int MinSellable(Guid roomTypeId, DateOnly arrival, DateOnly departure, SellContext context)
    {
        var min = int.MaxValue;
        for (var d = arrival; d < departure; d = d.AddDays(1)) min = Math.Min(min, Sellable(roomTypeId, d, context));
        return min == int.MaxValue ? 0 : min;
    }

    public IEnumerable<DayAvailability> All()
    {
        foreach (var t in facts.RoomTypes)
            for (var d = facts.From; d <= facts.To; d = d.AddDays(1))
                yield return Day(t, d);
    }

    /// <summary>Occupancy for pricing, in percent per date: (sold + unpicked blocks) ÷ (physical − out of order), all types together.</summary>
    public IReadOnlyDictionary<DateOnly, decimal> Occupancy()
    {
        var result = new Dictionary<DateOnly, decimal>();
        foreach (var byDate in All().GroupBy(x => x.Date))
        {
            var usable = byDate.Sum(x => x.Usable);
            var taken = byDate.Sum(x => x.Sold + x.BlockedRest);
            result[byDate.Key] = usable <= 0 ? (taken > 0 ? 100m : 0m) : Math.Min(100m, Math.Round(taken * 100m / usable, 2, MidpointRounding.AwayFromZero));
        }
        return result;
    }
}
