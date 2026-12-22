using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using B = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>The no-show cut-off job and the auto-assign batch (doc 1(c), 1(f)), run by the built-in job runner for one property.</summary>
public sealed class FrontDeskJobs(
    IPmsDbContext db, IDateTimeProvider clock, IBusinessDateProvider businessDates, ITransactionRunner tx, IReservationBilling billing,
    WaitlistMatcher waitlist, IServiceProvider services)
{
    public const string NoShowReason = "No-show at cut-off";

    /// <summary>
    /// Confirmed bookings past their cut-off become NoShow, each in its own transaction. Guaranteed ones carry the penalty (posted, deposits
    /// applied); others carry none. A booking already NoShow is not Confirmed any more, so a second run changes nothing.
    /// </summary>
    public Task<int> MarkNoShowsAsync(Guid propertyId, CancellationToken ct) => MarkAsync(propertyId, null, ct);

    /// <summary>
    /// Night audit step b (Phase 8): every booking still Confirmed with arrival on or before the day being closed becomes a no-show,
    /// without the clock cut-off (the audit is the day's cut-off). Same rules and idempotency as the job.
    /// </summary>
    public Task<int> MarkNoShowsForAuditAsync(Guid propertyId, DateOnly closing, CancellationToken ct) => MarkAsync(propertyId, closing, ct);

    private async Task<int> MarkAsync(Guid propertyId, DateOnly? auditDate, CancellationToken ct)
    {
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var zone = PropertyClock.Zone(property);
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = clock.UtcNow;
        var candidates = await db.Reservations.AsNoTracking()
            .Where(r => r.PropertyId == propertyId && r.Status == R.ReservationStatus.Confirmed && r.Arrival <= businessDate)
            .Select(r => new { r.Id, r.Arrival }).ToListAsync(ct);
        var due = auditDate is { } closing
            ? candidates.Where(c => c.Arrival <= closing).ToList()
            : candidates.Where(c => NoShowRules.IsPast(c.Arrival, property.NoShowCutoffTime, property.CheckInTime, zone, now)).ToList();

        var marked = 0;
        foreach (var c in due)
        {
            try
            {
                marked += await tx.RunAsync(async inner =>
                {
                    var res = await ReservationLoader.LoadAsync(db, c.Id, inner);
                    if (res.Status != R.ReservationStatus.Confirmed) return 0;
                    var guaranteed = NoShowRules.IsGuaranteed(res.Guarantee);
                    res.MarkNoShow(NoShowReason, businessDate, chargePenalty: guaranteed);
                    foreach (var t in res.ActiveRooms.Select(r => r.RoomTypeId).Distinct())
                        InventoryChanges.Record(db, propertyId, t, res.Arrival, res.Departure, "No-show", now);
                    if (guaranteed && res.PenaltyAmount is > 0m)
                        await billing.PostPenaltiesAsync(res, res.ActiveRooms.ToDictionary(r => r.Id, r => r.NoShowPenalty ?? 0m), noShow: true, inner);
                    await db.SaveChangesAsync(inner);
                    return 1;
                }, ct);
            }
            catch (Exception ex) when (ex is DomainException or ConflictException or DbUpdateException)
            {
                // One booking's failure must not stop the batch; the runner logs the count, and the next tick tries again.
            }
            finally
            {
                ((DbContext)db).ChangeTracker.Clear();
            }
        }
        if (marked > 0) await waitlist.MatchAsync(propertyId, ct);
        return marked;
    }

    /// <summary>Once local time passes <c>AutoAssignTime</c>, assigns rooms to the next business day's arrivals. Repeating it assigns only what is still open.</summary>
    public async Task<int> AutoAssignAsync(Guid propertyId, CancellationToken ct)
    {
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var local = NoShowRules.Local(clock.UtcNow, PropertyClock.Zone(property));
        if (TimeOnly.FromDateTime(local) < property.AutoAssignTime) return 0;
        var tomorrow = (await businessDates.GetBusinessDateAsync(propertyId, ct)).AddDays(1);
        var assigner = (RoomAssigner)services.GetService(typeof(RoomAssigner))!;
        var result = await tx.RunAsync(inner => assigner.AutoAssignAsync(tomorrow, inner), ct);
        return result.Assigned;
    }
}

// ---------- Undo ----------

public sealed record UndoNoShowCommand(Guid ReservationId, string Reason) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.NoShow;
}

internal sealed class UndoNoShowCommandValidator : AbstractValidator<UndoNoShowCommand>
{
    public UndoNoShowCommandValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReservationValidation.MaxReasonLength);
}

/// <summary>
/// Puts a no-show back to Confirmed with an availability check, and reverses its penalty: a void on the business date it was posted,
/// an adjustment after that. Deposits already applied stay on the folio as a credit for the stay.
/// </summary>
internal sealed class UndoNoShowCommandHandler(
    IPmsDbContext db, ITransactionRunner tx, IBusinessDateProvider businessDates, ICurrentUser user, IPermissionService permissions, BookingService booking,
    AssignedRooms assignedRooms, FolioService folios, IRequestHandler<VoidFolioEntryCommand, PostingResponse> voidEntry, IRequestHandler<AdjustFolioEntryCommand, PostingResponse> adjustEntry)
    : IRequestHandler<UndoNoShowCommand, Unit>
{
    public async Task<Unit> Handle(UndoNoShowCommand request, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(Permissions.Billing.FolioAdjust, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Billing.FolioAdjust);
        var propertyId = user.RequireProperty();
        var reason = request.Reason.Trim();
        return await tx.RunAsync(async ct =>
        {
            var res = await ReservationLoader.LoadAsync(db, request.ReservationId, ct);
            if (res.Status != R.ReservationStatus.NoShow) throw new R.InvalidStatusTransitionException(res.Status, R.ReservationStatus.Confirmed);
            var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
            res.UndoNoShow(reason, businessDate);
            await assignedRooms.UnassignTakenAsync(res, res.Arrival, res.Departure, ct);

            var needed = res.ActiveRooms.GroupBy(r => r.RoomTypeId).ToDictionary(g => g.Key, g => g.Count());
            var sell = await booking.SellContextAsync(res.GroupId, res.ChannelId, ct);
            await booking.LockAndCheckAsync(propertyId, res.Arrival, res.Departure, needed, sell, new AvailabilityExclusions(ReservationId: res.Id), null, ct);
            foreach (var t in needed.Keys) InventoryChanges.Record(db, propertyId, t, res.Arrival, res.Departure, "No-show undone", booking.Now);
            await db.SaveChangesAsync(ct);

            var code = await folios.Codes.SystemAsync(B.SystemCodeKeys.NoShowPenalty, ct);
            var folioIds = await db.Folios.Where(f => f.ReservationId == res.Id).Select(f => f.Id).ToListAsync(ct);
            var penalties = await db.FolioEntries.AsNoTracking()
                .Where(e => folioIds.Contains(e.FolioId) && e.TransactionCodeId == code.Id && e.Kind == B.EntryKind.Charge
                            && !db.FolioEntries.Any(v => v.VoidOfEntryId == e.Id))
                .ToListAsync(ct);
            foreach (var p in penalties)
            {
                var adjusted = (await db.FolioEntries.AsNoTracking().Where(a => a.AdjustmentOfEntryId == p.Id).ToListAsync(ct)).Sum(a => a.Amount);
                var left = p.Amount + adjusted;
                if (left == 0m) continue;
                if (p.BusinessDate == businessDate && adjusted == 0m) await voidEntry.Handle(new VoidFolioEntryCommand(p.Id, reason), ct);
                else await adjustEntry.Handle(new AdjustFolioEntryCommand(p.Id, new AdjustRequest(-left, reason)), ct);
            }
            return Unit.Value;
        }, cancellationToken);
    }
}
