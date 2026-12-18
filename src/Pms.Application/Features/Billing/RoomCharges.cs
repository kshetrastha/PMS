using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Rates.Pricing;
using D = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Billing;

/// <summary>
/// Nightly room charges (doc 4(a)). For every in-house room with a night on the business date: the room charge from the stored night price,
/// the stored package components on their own codes, and the taxes in force on the night, all under the room charge. Idempotent: the room
/// charge carries the key <c>night:{room}:{date}</c>, unique in the database, so a second run (or two at once) posts nothing.
/// </summary>
internal sealed class RoomChargePoster(IPmsDbContext db, FolioService folios, ITransactionRunner tx, ICurrentUser currentUser)
    : IRoomChargePoster
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Rate plans' tax-inclusive flag, read once per run (Phase 10, P3).</summary>
    private readonly Dictionary<Guid, bool> _taxInclusive = [];

    public static string Key(Guid reservationRoomId, DateOnly night) => $"night:{reservationRoomId}:{night:yyyy-MM-dd}";

    public async Task<RoomChargeRunResponse> PostRoomChargesAsync(Guid propertyId, DateOnly businessDate, CancellationToken cancellationToken)
    {
        if (currentUser.PropertyId != propertyId) throw new InvalidOperationException("Room charges run for the selected property.");
        var due = await (
            from n in db.ReservationNights
            join rr in db.ReservationRooms on n.ReservationRoomId equals rr.Id
            join r in db.Reservations on rr.ReservationId equals r.Id
            where n.Date == businessDate && r.Status == R.ReservationStatus.CheckedIn && !rr.IsCancelled
            orderby r.ConfirmationNumber, rr.LineNumber
            select new { ReservationId = r.Id, r.ConfirmationNumber, RoomId = rr.Id, rr.AssignedRoomId, n.Price }).ToListAsync(cancellationToken);

        var roomIds = due.Where(d => d.AssignedRoomId != null).Select(d => d.AssignedRoomId!.Value).Distinct().ToList();
        var numbers = await db.Rooms.AsNoTracking().Where(r => roomIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.RoomNumber, cancellationToken);
        // Phase 10 (P3): which nights are already posted, in one query instead of one per room. The unique posting key still guards a race.
        var keys = due.Select(d => Key(d.RoomId, businessDate)).ToList();
        var alreadyPosted = (await db.FolioEntries.AsNoTracking().Where(e => e.PostingKey != null && keys.Contains(e.PostingKey))
            .Select(e => e.PostingKey!).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var lines = new List<RoomChargeRunLine>();
        foreach (var d in due)
        {
            var key = Key(d.RoomId, businessDate);
            var number = d.AssignedRoomId is { } a ? numbers.GetValueOrDefault(a) : null;
            if (alreadyPosted.Contains(key))
            {
                lines.Add(new RoomChargeRunLine(d.ReservationId, d.ConfirmationNumber, d.RoomId, number, businessDate, d.Price.Amount, false, "Already posted"));
                continue;
            }
            try
            {
                var total = await tx.RunAsync(ct => PostNightAsync(d.ReservationId, d.RoomId, businessDate, key, ct), cancellationToken);
                lines.Add(new RoomChargeRunLine(d.ReservationId, d.ConfirmationNumber, d.RoomId, number, businessDate, total, true, null));
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("23505") == true)
            {
                folios.Codes.Forget(); // the failed transaction was rolled back and the change tracker cleared
                lines.Add(new RoomChargeRunLine(d.ReservationId, d.ConfirmationNumber, d.RoomId, number, businessDate, d.Price.Amount, false, "Already posted"));
            }
            catch (DomainException ex)
            {
                folios.Codes.Forget();
                lines.Add(new RoomChargeRunLine(d.ReservationId, d.ConfirmationNumber, d.RoomId, number, businessDate, d.Price.Amount, false, ex.Message));
            }
            catch
            {
                folios.Codes.Forget();
                throw;
            }
        }
        return new RoomChargeRunResponse(businessDate, lines.Count(l => l.Posted), lines.Count(l => !l.Posted), lines);
    }

    /// <summary>
    /// Posts any of a stay's nights before <paramref name="beforeDate"/> that the nightly run missed (check-out, Phase 6). Runs inside the
    /// caller's transaction; idempotent by the same posting key as the nightly run.
    /// </summary>
    public async Task<int> PostMissingNightsAsync(Guid reservationId, DateOnly beforeDate, CancellationToken cancellationToken)
    {
        var nights = await (
            from n in db.ReservationNights
            join rr in db.ReservationRooms on n.ReservationRoomId equals rr.Id
            where rr.ReservationId == reservationId && !rr.IsCancelled && n.Date < beforeDate
            select new { RoomId = rr.Id, n.Date }).ToListAsync(cancellationToken);
        var posted = 0;
        foreach (var n in nights.OrderBy(x => x.Date))
        {
            var key = Key(n.RoomId, n.Date);
            if (await db.FolioEntries.AnyAsync(e => e.PostingKey == key, cancellationToken)) continue;
            await PostNightAsync(reservationId, n.RoomId, n.Date, key, cancellationToken);
            posted++;
        }
        return posted;
    }

    private async Task<decimal> PostNightAsync(Guid reservationId, Guid roomId, DateOnly night, string key, CancellationToken ct)
    {
        var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Nights).Include(r => r.Rooms).ThenInclude(r => r.Guests)
            .SingleAsync(r => r.Id == reservationId, ct);
        var room = res.Rooms.Single(r => r.Id == roomId);
        var stored = room.Nights.Single(n => n.Date == night);
        // Split-rate stays (Phase 7): each night posts on its own plan.
        var planId = stored.RatePlanId == Guid.Empty ? room.RatePlanId : stored.RatePlanId;
        if (!_taxInclusive.TryGetValue(planId, out var taxInclusive))
            _taxInclusive[planId] = taxInclusive = await db.RatePlans.AsNoTracking().Where(p => p.Id == planId).Select(p => p.TaxInclusive).SingleAsync(ct);
        var folio = await folios.RoomFolioAsync(res, room, ct);
        var nationality = await folios.NationalityAsync(folio, ct);
        var posting = D.NightPostingCalculator.Calculate(stored.Price.Amount, StoredComponents(stored.BreakdownJson), await folios.TaxesAsync(ct),
            taxInclusive, night, res.Arrival, room.Adults + room.Children, nationality, res.CurrencyCode);

        var ctx = await folios.ContextAsync(ct);
        var roomCode = await folios.Codes.SystemAsync(D.SystemCodeKeys.RoomCharge, ct);
        var (target, w) = await folios.ResolveTargetAsync(folio, roomCode, night, ct);
        await folios.Locks.LockWindowsAsync([w.Id], ct);
        D.FolioEntry Line(D.TransactionCode code, D.EntryKind kind, decimal amount, string? description, D.FolioEntry? parent, string? taxCode, string? postingKey) =>
            D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = target, Window = w, Code = code, Kind = kind, Amount = amount, ServiceDate = night, Description = description, Parent = parent,
                TaxCode = taxCode, PostingKey = postingKey, Reference = res.ConfirmationNumber, SourceSystem = "NightAudit",
                ReservationId = res.Id, ReservationRoomId = room.Id, RoutedFromFolioId = target.Id != folio.Id ? folio.Id : null,
                UnitPrice = parent is null ? stored.Price.Amount : null,
            }, ctx);

        var parentEntry = Line(roomCode, D.EntryKind.Charge, posting.RoomRevenue, $"Room charge {night:dd MMM yyyy}", null, null, key);
        var entries = new List<D.FolioEntry> { parentEntry };
        foreach (var c in posting.Components)
            entries.Add(Line(await folios.Codes.SystemAsync(D.SystemCodeKeys.Package(c.Category), ct), D.EntryKind.Child, c.Amount, c.Name, parentEntry, null, null));
        foreach (var t in posting.Taxes)
            entries.Add(Line(await folios.Codes.ForTaxAsync(t.Code, t.Name, t.RevenueAccountCode, ct), D.EntryKind.Child, t.Amount, t.Name, parentEntry, t.Code, null));
        db.FolioEntries.AddRange(entries);
        await db.SaveChangesAsync(ct);
        return posting.Total;
    }

    private sealed record StoredBreakdown(List<ComponentLine>? Components);

    internal static IReadOnlyList<ComponentLine> StoredComponents(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredBreakdown>(string.IsNullOrWhiteSpace(json) ? "{}" : json, Json)?.Components ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

public sealed record RunRoomChargesCommand(DateOnly? BusinessDate) : IRequest<RoomChargeRunResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.RoomCharges;
}

internal sealed class RunRoomChargesCommandHandler(IRoomChargePoster poster, ICurrentUser currentUser, IBusinessDateProvider businessDates)
    : IRequestHandler<RunRoomChargesCommand, RoomChargeRunResponse>
{
    public async Task<RoomChargeRunResponse> Handle(RunRoomChargesCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var today = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var date = request.BusinessDate ?? today;
        if (date > today) throw new DomainException("Room charges cannot be posted for a future business date.");
        return await poster.PostRoomChargesAsync(propertyId, date, cancellationToken);
    }
}
