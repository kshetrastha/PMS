using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Properties;
using Pms.Contracts.Reporting;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Reporting;
using H = Pms.Domain.Housekeeping;
using K = Pms.Contracts.Reporting.ReportColumnKind;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reporting;

// ---------- Rate discrepancies (6i, plan section 7) ----------

internal sealed class RateDiscrepancyReport : ReportDefinition
{
    internal sealed record Finding(DateOnly Date, string? Room, string? Guest, string Confirmation, string Plan, decimal Snapshot, decimal? PlanPrice,
        decimal? Posted, decimal? Difference, string Cause, string? User, string? Reason);

    private static readonly SortMap<Finding> Sort = new("date",
        SortMap<Finding>.Key("date", f => f.Date).Then(f => f.Confirmation).Then(f => f.Cause),
        SortMap<Finding>.Key("confirmation", f => f.Confirmation).Then(f => f.Date),
        SortMap<Finding>.Key("cause", f => f.Cause).Then(f => f.Date),
        SortMap<Finding>.Key("difference", f => f.Difference));

    public override ReportInfo Info => Info_(ReportNames.RateDiscrepancies, "Rate discrepancies", "Audit",
        "Nights whose posted room charge differs from the stored rate, manual prices, calendar overrides, mid-stay repricing and corrections (6i).",
        Permissions.Reports.Financial, ReportFilters.DateRange | ReportFilters.Search | ReportFilters.Status,
        "PostedDiffers", "ManualPrice", "NotPlanPrice", "CalendarOverride", "MidStayChange", "Correction");

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-7), businessDate.AddDays(-1));

    public override int MaxDays => 93;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("date", "Night", K.Date, true), C("room", "Room"), C("guest", "Guest"), C("confirmation", "Confirmation", K.Text, true), C("plan", "Rate plan"),
        C("snapshot", "Stored rate", K.Money), C("planPrice", "Plan price", K.Money), C("posted", "Posted", K.Money), C("difference", "Difference", K.Money, true),
        C("cause", "Cause", K.Text, true), C("user", "User"), C("reason", "Reason"),
    ];

    public override async Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var findings = await FindAsync(ctx, ct);
        if (ctx.Status is { } cause) findings = findings.Where(f => f.Cause.Equals(cause, StringComparison.OrdinalIgnoreCase)).ToList();
        if (ctx.Query.Term is { } term)
            findings = findings.Where(f => f.Confirmation.Contains(term, StringComparison.OrdinalIgnoreCase)
                                           || (f.Guest?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        return PageInMemory(findings, Sort, w, f => Row(Cell.Of(f.Date), f.Room, f.Guest, f.Confirmation, f.Plan, Cell.Of(f.Snapshot), Cell.Of(f.PlanPrice),
            Cell.Of(f.Posted), Cell.Of(f.Difference), f.Cause, f.User, f.Reason),
            notes: ["Plan price = the calendar override if one applied, else the plan's base price, as stored when the night was priced.",
                "Posted = the net room charge for the night after voids, adjustments and allowances."]);
    }

    private static async Task<List<Finding>> FindAsync(ReportContext ctx, CancellationToken ct)
    {
        var db = ctx.Db;
        var nights = await (from n in db.ReservationNights
                            join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
                            join r in db.Reservations on l.ReservationId equals r.Id
                            join p in db.RatePlans on n.RatePlanId equals p.Id
                            join g in db.Guests on r.BookerGuestId equals g.Id
                            join rm in db.Rooms on l.AssignedRoomId equals rm.Id into rmj
                            from rm in rmj.DefaultIfEmpty()
                            where n.Date >= ctx.From && n.Date <= ctx.To && !l.IsCancelled
                                  && (r.Status == R.ReservationStatus.CheckedIn || r.Status == R.ReservationStatus.CheckedOut)
                            select new
                            {
                                LineId = l.Id, n.Date, n.RoomTypeId, n.RatePlanId, Price = n.Price.Amount, RoomRevenue = n.RoomRevenue.Amount, n.BreakdownJson,
                                n.ManualPriceReason, r.ConfirmationNumber, PlanCode = p.Code, Guest = g.LastName + ", " + g.FirstName,
                                Room = rm == null ? null : rm.RoomNumber, ReservationId = r.Id,
                            }).ToListAsync(ct);
        if (nights.Count == 0) return [];

        var lineIds = nights.Select(n => n.LineId).Distinct().ToList();
        // Room-charge entries of these nights: the charge (posting key) and corrections that point at it.
        var charges = await db.FolioEntries.AsNoTracking()
            .Where(e => e.ReservationRoomId != null && lineIds.Contains(e.ReservationRoomId.Value) && e.Category == B.TransactionCategory.Room
                        && e.ServiceDate >= ctx.From && e.ServiceDate <= ctx.To)
            .Select(e => new { e.Id, e.ReservationRoomId, e.ServiceDate, e.Kind, e.PostingKey, e.Debit, e.Credit, e.VoidOfEntryId, e.AdjustmentOfEntryId,
                e.PostedBy, e.Reason })
            .ToListAsync(ct);
        var overrides = await db.RateOverrides.AsNoTracking().Where(o => o.IsActive && o.Date >= ctx.From && o.Date <= ctx.To)
            .Select(o => new { o.RatePlanId, o.RoomTypeId, o.Date, Price = o.Price.Amount, o.Reason, o.CreatedBy, o.UpdatedBy }).ToListAsync(ct);
        var changes = await db.StayChanges.AsNoTracking()
            .Where(s => s.LineId != null && lineIds.Contains(s.LineId.Value) && (s.Kind == H.StayChangeKind.RateSplit || s.Kind == H.StayChangeKind.Move))
            .Select(s => new { s.LineId, s.Kind, s.FromDate, s.ToDate, s.UserId, s.Reason }).ToListAsync(ct);
        // Only nights priced by hand need to know who did it (Phase 10, P1: no audit lookup for every reservation in the range).
        var reservationIds = nights.Where(n => n.ManualPriceReason != null).Select(n => n.ReservationId).Distinct().Select(id => id.ToString()).ToList();
        var manualAudits = reservationIds.Count == 0 ? [] : await db.AuditLogs.AsNoTracking()
            .Where(a => a.PropertyId == ctx.Property.Id && a.EntityName == "Reservation" && reservationIds.Contains(a.EntityId))
            .Select(a => new { a.EntityId, ActorId = a.UserId, a.TimestampUtc }).ToListAsync(ct);
        var users = await AuditMapping.UserNamesAsync(db,
            charges.Select(c => c.PostedBy).Concat(overrides.Select(o => o.UpdatedBy ?? o.CreatedBy)).Concat(changes.Select(c => c.UserId))
                .Concat(manualAudits.Select(a => a.ActorId)), ct);
        string? Name(Guid? id) => id is { } u ? users.GetValueOrDefault(u, "?") : "System";

        // Phase 10 (P1): look-ups by key instead of scanning every list for every night (the report was quadratic in its range).
        var chargeByKey = charges.Where(c => c.PostingKey != null).GroupBy(c => c.PostingKey!).ToDictionary(g => g.Key, g => g.First());
        var correctionsOf = charges.SelectMany(c => new[] { c.VoidOfEntryId, c.AdjustmentOfEntryId }.Where(id => id != null).Select(id => (Of: id!.Value, c)))
            .ToLookup(x => x.Of, x => x.c);
        var overrideOf = overrides.GroupBy(o => (o.RatePlanId, o.RoomTypeId, o.Date)).ToDictionary(g => g.Key, g => g.First());
        var changesOf = changes.ToLookup(c => c.LineId);
        var firstManualAudit = manualAudits.GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.TimestampUtc).First());

        var findings = new List<Finding>();
        foreach (var n in nights)
        {
            var (planPrice, hasOverride, adjusted) = Breakdown(n.BreakdownJson);
            var key = RoomChargePoster.Key(n.LineId, n.Date);
            var charge = chargeByKey.GetValueOrDefault(key);
            var corrections = charge is null ? [] : correctionsOf[charge.Id].Distinct().ToList();
            decimal? posted = charge is null ? null : charge.Debit - charge.Credit + corrections.Sum(c => c.Debit - c.Credit);

            Finding F(string cause, decimal? diff, string? user, string? reason) =>
                new(n.Date, n.Room, n.Guest, n.ConfirmationNumber, n.PlanCode, n.Price, planPrice, posted, diff, cause, user, reason);

            if (posted is { } p && p != n.RoomRevenue) findings.Add(F("PostedDiffers", p - n.RoomRevenue, null, null));
            if (n.ManualPriceReason is not null)
            {
                var who = firstManualAudit.GetValueOrDefault(n.ReservationId.ToString());
                findings.Add(F("ManualPrice", planPrice is { } pp ? n.Price - pp : null, who is null ? null : Name(who.ActorId), n.ManualPriceReason));
            }
            else if (planPrice is { } pp2 && !adjusted && pp2 != n.Price) findings.Add(F("NotPlanPrice", n.Price - pp2, null, null));
            var ov = overrideOf.GetValueOrDefault((n.RatePlanId, n.RoomTypeId, n.Date));
            if (ov is not null || hasOverride)
                findings.Add(F("CalendarOverride", planPrice is { } pp3 ? n.Price - pp3 : null, ov is null ? null : Name(ov.UpdatedBy ?? ov.CreatedBy), ov?.Reason));
            foreach (var c in changesOf[n.LineId].Where(c => (c.FromDate is null || c.FromDate <= n.Date) && (c.ToDate is null || n.Date < c.ToDate)))
                findings.Add(F("MidStayChange", null, Name(c.UserId), $"{c.Kind}: {c.Reason}"));
            foreach (var c in corrections)
                findings.Add(F("Correction", c.Debit - c.Credit, Name(c.PostedBy), $"{c.Kind}: {c.Reason}"));
        }
        return findings;
    }

    /// <summary>The plan price stored with the night (calendar override if any, else the base) and whether seasons or rules changed it.</summary>
    private static (decimal? PlanPrice, bool Override, bool Adjusted) Breakdown(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            static JsonElement? Get(JsonElement e, string name) =>
                e.ValueKind == JsonValueKind.Object && (e.TryGetProperty(name, out var v) || e.TryGetProperty(char.ToUpperInvariant(name[0]) + name[1..], out v))
                && v.ValueKind != JsonValueKind.Null ? v : null;
            var over = Get(root, "overridePrice") is { ValueKind: JsonValueKind.Number } o ? o.GetDecimal() : (decimal?)null;
            var basePrice = Get(root, "basePrice") is { ValueKind: JsonValueKind.Number } b ? b.GetDecimal() : (decimal?)null;
            var adjusted = Get(root, "adjustments") is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0
                           || Get(root, "seasonName") is { ValueKind: JsonValueKind.String }
                           || Get(root, "parentPrice") is { ValueKind: JsonValueKind.Number };
            return (over ?? basePrice, over is not null, adjusted);
        }
        catch (JsonException)
        {
            return (null, false, true);
        }
    }
}

// ---------- Housekeeping discrepancies (6j, plan section 8) ----------

internal sealed class HousekeepingDiscrepancyReport : ReportDefinition
{
    internal sealed record Finding(string Room, int Floor, string Kind, string FrontOffice, string? Housekeeping, int Registered, int? Counted,
        string? Confirmation, string? CountedBy, DateTime? CountedAt, string? Note);

    private static readonly SortMap<Finding> Sort = new("room",
        SortMap<Finding>.Key("room", f => f.Room),
        SortMap<Finding>.Key("kind", f => f.Kind).Then(f => f.Room),
        SortMap<Finding>.Key("floor", f => f.Floor).Then(f => f.Room));

    public override ReportInfo Info => Info_(ReportNames.HousekeepingDiscrepancies, "Housekeeping discrepancies", "Audit",
        "Front-office occupancy against the housekeeping room count: skips, sleeps, person differences and rooms not counted (6j).",
        Permissions.Reports.Read, ReportFilters.Date | ReportFilters.Status, "Skip", "Sleep", "Persons", "NotCounted");

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("room", "Room", K.Text, true), C("floor", "Floor", K.Integer, true), C("kind", "Discrepancy", K.Text, true), C("frontOffice", "Front office"),
        C("housekeeping", "Housekeeping"), C("registered", "Registered persons", K.Integer), C("counted", "Counted persons", K.Integer),
        C("confirmation", "Confirmation"), C("countedBy", "Counted by"), C("countedAt", "Counted at", K.DateTime), C("note", "Note"),
    ];

    public override async Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var findings = await FindAsync(ctx.Db, ctx.Date, ctx.BusinessDate, ct);
        var counted = findings.Count(f => f.Kind != nameof(D.HousekeepingDiscrepancyKind.NotCounted));
        if (ctx.Status is { } kind) findings = findings.Where(f => f.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)).ToList();
        var notes = new List<string>
        {
            "Skip: front office occupied, housekeeping vacant. Sleep: front office vacant, housekeeping occupied.",
        };
        return PageInMemory(findings, Sort, w, f => Row(f.Room, Cell.Of(f.Floor), f.Kind, f.FrontOffice, f.Housekeeping, Cell.Of(f.Registered), Cell.Of(f.Counted),
            f.Confirmation, f.CountedBy, Cell.Local(f.CountedAt, ctx.Zone), f.Note), notes: notes);
    }

    public static async Task<List<Finding>> FindAsync(IPmsDbContext db, DateOnly day, DateOnly businessDate, CancellationToken ct)
    {
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.IsActive).Select(r => new { r.Id, r.RoomNumber, r.Floor }).ToListAsync(ct);
        var current = day >= businessDate;
        var inHouse = await (from n in db.ReservationNights
                             join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
                             join r in db.Reservations on l.ReservationId equals r.Id
                             where n.Date == day && !l.IsCancelled && l.AssignedRoomId != null
                                   && (r.Status == R.ReservationStatus.CheckedIn || (!current && r.Status == R.ReservationStatus.CheckedOut))
                             select new { RoomId = l.AssignedRoomId!.Value, Persons = l.Adults + l.Children, r.ConfirmationNumber }).ToListAsync(ct);
        var lines = await (from l in db.HousekeepingRoomCountLines
                           join c in db.HousekeepingRoomCounts on l.CountId equals c.Id
                           join u in db.Users on c.UserId equals (Guid?)u.Id into uj
                           from u in uj.DefaultIfEmpty()
                           where c.BusinessDate == day
                           select new { l.RoomId, l.Observed, l.Persons, l.Note, c.AtUtc, User = u == null ? null : u.UserName }).ToListAsync(ct);
        var latest = lines.GroupBy(l => l.RoomId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.AtUtc).First());

        var findings = new List<Finding>();
        foreach (var room in rooms)
        {
            var stays = inHouse.Where(i => i.RoomId == room.Id).ToList();
            var occupied = stays.Count > 0;
            var registered = stays.Sum(s => s.Persons);
            var count = latest.GetValueOrDefault(room.Id);
            var kind = D.DiscrepancyRules.Classify(occupied, count?.Observed, count?.Persons, registered);
            if (kind is null) continue;
            findings.Add(new Finding(room.RoomNumber, room.Floor, kind.Value.ToString(), occupied ? "Occupied" : "Vacant", count?.Observed.ToString(), registered,
                count?.Persons, stays.FirstOrDefault()?.ConfirmationNumber, count?.User, count?.AtUtc, count?.Note));
        }
        return findings;
    }
}

// ---------- Room count (housekeeping submits its observed occupancy) ----------

public sealed record GetRoomCountSheetQuery(DateOnly? Date) : IRequest<RoomCountSheet>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Read;
}

public sealed record SubmitRoomCountCommand(RoomCountRequest Data) : IRequest<RoomCountSheet>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Update;
}

internal sealed class SubmitRoomCountCommandValidator : AbstractValidator<SubmitRoomCountCommand>
{
    public SubmitRoomCountCommandValidator()
    {
        RuleFor(x => x.Data.Lines).NotEmpty().WithMessage("Count at least one room.").Must(l => l.Count <= 2000)
            .Must(l => l.Select(x => x.RoomId).Distinct().Count() == l.Count).WithMessage("A room can be counted once per submission.")
            .OverridePropertyName(nameof(RoomCountRequest.Lines));
        RuleForEach(x => x.Data.Lines).ChildRules(l =>
        {
            l.RuleFor(x => x.Persons).InclusiveBetween(0, 20).When(x => x.Persons is not null);
            l.RuleFor(x => x.Note).MaximumLength(200);
            l.RuleFor(x => x.Persons).Must(p => p is null or 0).When(x => x.Observed == ObservedOccupancy.Vacant)
                .WithMessage("A vacant room has no persons.");
        }).OverridePropertyName(nameof(RoomCountRequest.Lines));
    }
}

internal sealed class RoomCountHandlers(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, IDateTimeProvider clock)
    : IRequestHandler<GetRoomCountSheetQuery, RoomCountSheet>, IRequestHandler<SubmitRoomCountCommand, RoomCountSheet>
{
    public async Task<RoomCountSheet> Handle(GetRoomCountSheetQuery request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        return await SheetAsync(request.Date ?? await businessDates.GetBusinessDateAsync(id, cancellationToken), cancellationToken);
    }

    public async Task<RoomCountSheet> Handle(SubmitRoomCountCommand request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var day = await businessDates.GetBusinessDateAsync(id, cancellationToken);
        var roomIds = request.Data.Lines.Select(l => l.RoomId).ToList();
        var known = await db.Rooms.Where(r => r.IsActive && roomIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken);
        if (known.Count != roomIds.Count) throw new NotFoundException("Room", roomIds.First(r => !known.Contains(r)));
        var count = new D.HousekeepingRoomCount(id, day, user.UserId, clock.UtcNow);
        foreach (var l in request.Data.Lines) count.Add(l.RoomId, l.Observed.Map<D.ObservedOccupancy>(), l.Persons, l.Note);
        db.HousekeepingRoomCounts.Add(count);
        await db.SaveChangesAsync(cancellationToken);
        return await SheetAsync(day, cancellationToken);
    }

    private async Task<RoomCountSheet> SheetAsync(DateOnly day, CancellationToken ct)
    {
        var rooms = await (from r in db.Rooms
                           join t in db.RoomTypes on r.RoomTypeId equals t.Id
                           where r.IsActive
                           select new { r.Id, r.RoomNumber, r.Floor, t.Code }).ToListAsync(ct);
        var lines = await (from l in db.HousekeepingRoomCountLines
                           join c in db.HousekeepingRoomCounts on l.CountId equals c.Id
                           where c.BusinessDate == day
                           select new { l.RoomId, l.Observed, l.Persons, l.Note, c.AtUtc, c.UserId }).ToListAsync(ct);
        var latest = lines.GroupBy(l => l.RoomId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.AtUtc).First());
        var last = lines.OrderByDescending(l => l.AtUtc).FirstOrDefault();
        var users = await AuditMapping.UserNamesAsync(db, [last?.UserId], ct);
        var comparer = Domain.FrontDesk.RoomNumberComparer.Instance;
        return new RoomCountSheet(day,
            rooms.OrderBy(r => r.Floor).ThenBy(r => r.RoomNumber, comparer).Select(r =>
            {
                var l = latest.GetValueOrDefault(r.Id);
                return new RoomCountSheetRow(r.Id, r.RoomNumber, r.Floor, r.Code, l?.Observed.Map<ObservedOccupancy>(), l?.Persons, l?.Note);
            }).ToList(),
            last?.AtUtc, last?.UserId is { } u ? users.GetValueOrDefault(u) : null);
    }
}
