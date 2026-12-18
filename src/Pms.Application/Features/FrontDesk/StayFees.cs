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
