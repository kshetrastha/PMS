using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Security;
using Pms.Domain.FrontDesk;
using Pms.Domain.Housekeeping;
using B = Pms.Domain.Billing;
using Property = Pms.Domain.Properties.Property;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>
/// Early check-in and late check-out fees (doc 3(b), approved defaults 9 and 10). The suggestion is a share of the first (or last) night's room
/// price, summed over the stay's rooms, and is posted as one charge (codes 1040 / 1030, room taxes) on the first room's folio. The desk may
/// charge more; charging less than suggested, or nothing, needs folio.adjust and a waiver reason.
/// </summary>
internal sealed class StayFees(IPmsDbContext db, FolioService folios, IPermissionService permissions, IDateTimeProvider clock)
{
    public FeeSuggestion? EarlyCheckIn(Property p, R.Reservation res)
    {
        if (!p.EarlyCheckInFeeEnabled) return null;
        var first = res.ActiveRooms.Sum(l => l.Nights.Where(n => n.Date == res.Arrival).Sum(n => n.Price.Amount));
        return StayFeeRules.EarlyCheckIn(res.Arrival, NoShowRules.Local(clock.UtcNow, PropertyClock.Zone(p)), p.CheckInTime, p.EarlyCheckInGraceMinutes,
            p.EarlyCheckInFullNightBefore, p.EarlyCheckInHalfPercent, first);
    }

    /// <summary>The fee for leaving at <paramref name="at"/> (local; default now), less what was already posted for an agreed late check-out.</summary>
    public async Task<FeeSuggestion?> LateCheckOutAsync(Property p, R.Reservation res, DateTime? at, CancellationToken ct)
    {
        if (!p.LateCheckOutFeeEnabled) return null;
        var last = res.ActiveRooms.Sum(l => l.Nights.Where(n => n.Date == res.Departure.AddDays(-1)).Sum(n => n.Price.Amount));
        var local = at ?? NoShowRules.Local(clock.UtcNow, PropertyClock.Zone(p));
        var s = StayFeeRules.LateCheckOut(res.Departure, local, p.CheckOutTime, p.LateCheckOutGraceMinutes, p.LateCheckOutFullNightAfter,
            p.LateCheckOutHalfPercent, last);
        if (s is null) return null;
        var posted = await PostedAsync(res.Id, B.SystemCodeKeys.LateCheckOutFee, ct);
        return s.Amount - posted <= 0m ? null : s with { Amount = s.Amount - posted };
    }

    public static FeeSuggestionDto? Dto(FeeSuggestion? s, string currency) => s is null ? null : new FeeSuggestionDto(s.Amount, s.Percent, s.Reason, currency);

    /// <summary>The amount to post: the suggestion unless the desk set another. Less than suggested needs folio.adjust and a reason.</summary>
    public async Task<decimal> DecideAsync(FeeSuggestion? suggestion, decimal? requested, string? waiverReason, string feeField, string reasonField,
        CancellationToken ct)
    {
        var suggested = suggestion?.Amount ?? 0m;
        var amount = requested ?? suggested;
        if (amount < 0m) throw new ValidationException([new FluentValidation.Results.ValidationFailure(feeField, "The fee cannot be negative.")]);
        if (amount < suggested)
        {
            if (!await permissions.HasPermissionAsync(Permissions.Billing.FolioAdjust, ct)) throw new ForbiddenAccessException(Permissions.Billing.FolioAdjust);
            if (string.IsNullOrWhiteSpace(waiverReason))
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(reasonField,
                    $"The suggested fee is {suggested:0.00}: give the reason for charging less.")]);
        }
        return B.FolioEntry.Round(amount);
    }

    /// <summary>
    /// What <see cref="PostAsync"/> would post for <paramref name="amount"/>, without posting: the window it lands on (routing included)
    /// and the total with tax. Null when the stay has no folio yet. Read only: nothing is saved.
    /// </summary>
    public async Task<FeePreview?> PreviewAsync(R.Reservation res, string systemKey, decimal amount, CancellationToken ct)
    {
        var lines = res.ActiveRooms.OrderBy(l => l.LineNumber).Select(l => l.Id).ToList();
        var folio = await db.Folios.Include(f => f.Windows).Where(f => f.ReservationId == res.Id && f.ReservationRoomId != null
                                                                    && lines.Contains(f.ReservationRoomId.Value) && f.Status == B.FolioStatus.Open)
            .ToListAsync(ct) is { Count: > 0 } open
            ? open.OrderBy(f => lines.IndexOf(f.ReservationRoomId!.Value)).First()
            : null;
        if (folio is null) return null;

        var ctx = await folios.ContextAsync(ct);
        var code = await folios.Codes.SystemAsync(systemKey, ct);
        var (target, window) = await folios.ResolveTargetAsync(folio, code, ctx.BusinessDate, ct);
        var gross = Gross(B.FolioEntry.Round(amount), code, await folios.TaxesAsync(ct), ctx.BusinessDate, await folios.NationalityAsync(folio, ct));
        // Total with tax = fee × factor + fixed (percentage taxes and per-night amounts), so the page can follow a fee the desk types in.
        var nationality = await folios.NationalityAsync(folio, ct);
        var g100 = Gross(100m, code, await folios.TaxesAsync(ct), ctx.BusinessDate, nationality);
        var g200 = Gross(200m, code, await folios.TaxesAsync(ct), ctx.BusinessDate, nationality);
        var factor = (g200 - g100) / 100m;
        return new FeePreview(target.Id, window.Number, gross, factor, g100 - 100m * factor);
    }

    private static decimal Gross(decimal amount, B.TransactionCode code, IReadOnlyList<Pms.Domain.Taxes.TaxDefinition> taxes, DateOnly date, string? nationality)
    {
        var t = B.ChargeTaxCalculator.Calculate(amount, code.TaxCategory, code.PriceIncludesTax, taxes, date, nationality);
        return t.Net + t.Taxes.Sum(x => x.Amount);
    }

    public async Task PostAsync(R.Reservation res, string systemKey, decimal amount, string description, CancellationToken ct)
    {
        if (amount <= 0m) return;
        var list = await folios.OpenReservationFoliosAsync(res, null, ct);
        var first = res.ActiveRooms.OrderBy(l => l.LineNumber).First(l => list.Any(f => f.ReservationRoomId == l.Id));
        var folio = list.Single(f => f.ReservationRoomId == first.Id);
        var ctx = await folios.ContextAsync(ct);
        var code = await folios.Codes.SystemAsync(systemKey, ct);
        await folios.PostChargeAsync(folio, null, code, 1m, amount, description, res.ConfirmationNumber, "FrontDesk", ctx.BusinessDate, null,
            B.EntryKind.Charge, ctx, ct);
    }

    private async Task<decimal> PostedAsync(Guid reservationId, string systemKey, CancellationToken ct) =>
        await (from e in db.FolioEntries
               join c in db.TransactionCodes on e.TransactionCodeId equals c.Id
               where e.ReservationId == reservationId && c.SystemKey == systemKey && e.Kind == B.EntryKind.Charge
               select (decimal?)(e.Debit - e.Credit)).SumAsync(ct) ?? 0m;
}

/// <summary>Where a stay fee would land and what it would cost with tax (<see cref="StayFees.PreviewAsync"/>).</summary>
internal sealed record FeePreview(Guid FolioId, int WindowNumber, decimal Total, decimal TaxFactor, decimal TaxFixed);
