using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Contracts.StayView;
using Pms.Domain.Common;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.StayView;

/// <summary>Prices a change and lists what to know about it. Saves nothing.</summary>
public sealed record PreviewStayChangeQuery(Guid ReservationId, StayChangeRequest Data) : IRequest<StayChangeResult>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

/// <summary>Changes a stay's dates, room or both. The handler also asks for the permission of each part (dates, assignment, in-house move).</summary>
public sealed record ApplyStayChangeCommand(Guid ReservationId, StayChangeRequest Data) : IRequest<StayChangeResult>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal static class StayChangeValidation
{
    public static void Rules<T>(AbstractValidator<T> v, Func<T, StayChangeRequest> get)
    {
        v.RuleFor(x => get(x).LineId).NotEmpty().OverridePropertyName(nameof(StayChangeRequest.LineId));
        v.RuleFor(x => get(x).Departure).GreaterThan(x => get(x).Arrival).WithMessage("Departure must be after arrival.")
            .Must((x, d) => d.DayNumber - get(x).Arrival.DayNumber <= R.Reservation.MaxNights)
            .WithMessage($"A stay can be at most {R.Reservation.MaxNights} nights.").OverridePropertyName(nameof(StayChangeRequest.Departure));
        v.RuleFor(x => get(x).Rate).IsInEnum().OverridePropertyName(nameof(StayChangeRequest.Rate));
        v.RuleFor(x => get(x).Reason).MaximumLength(500).OverridePropertyName(nameof(StayChangeRequest.Reason));
    }
}

internal sealed class PreviewStayChangeQueryValidator : AbstractValidator<PreviewStayChangeQuery>
{
    public PreviewStayChangeQueryValidator() => StayChangeValidation.Rules(this, x => x.Data);
}

internal sealed class ApplyStayChangeCommandValidator : AbstractValidator<ApplyStayChangeCommand>
{
    public ApplyStayChangeCommandValidator() => StayChangeValidation.Rules(this, x => x.Data);
}

/// <summary>
/// Turns one drag or form into the existing operations: modify and assign before arrival; move, extend and shorten in house. So the calendar
/// cannot do anything the other screens could not.
/// </summary>
internal sealed class StayChanger(IPmsDbContext db, ReservationUpdater updater, RoomAssigner assigner, MidStayService midStay, IPermissionService permissions)
{
    public const string DefaultReason = "Changed on Stay View";

    public async Task<StayChangeResult> ApplyAsync(Guid reservationId, StayChangeRequest d, CancellationToken ct)
    {
        var res = await ReservationLoader.LoadAsync(db, reservationId, ct);
        if (res.Version != d.Version) throw new ConflictException("This booking was changed by someone else. The calendar has been refreshed; try again.");
        var line = res.Line(d.LineId);
        var inHouse = res.Status == R.ReservationStatus.CheckedIn;
        if (!inHouse && !res.IsModifiable) throw new DomainException($"A {res.Status} booking cannot be changed.", ReservationErrorCodes.NotModifiable);

        var reason = string.IsNullOrWhiteSpace(d.Reason) ? DefaultReason : d.Reason.Trim();
        var (oldArrival, oldDeparture, oldRoomId, oldTypeId, oldTotal) = (res.Arrival, res.Departure, line.AssignedRoomId, line.RoomTypeId, res.Total.Amount);
        var datesChange = d.Arrival != res.Arrival || d.Departure != res.Departure;
        var newRoomId = d.RoomId is { } r && r != oldRoomId ? r : (Guid?)null;
        if (!datesChange && newRoomId is null) throw new DomainException("Nothing changes: these are the booking's dates and room.", "nothing_changed");
        if (datesChange) await RequireAsync(Permissions.Reservations.Update, ct);
        if (newRoomId is not null) await RequireAsync(inHouse ? Permissions.FrontDesk.RoomMove : Permissions.FrontDesk.RoomAssign, ct);

        var target = newRoomId is { } id
            ? await db.Rooms.Where(x => x.Id == id && x.IsActive).Select(x => new { x.RoomNumber, x.RoomTypeId, x.HousekeepingState }).SingleOrDefaultAsync(ct)
              ?? throw new NotFoundException("Room", id)
            : null;
        var typeChanges = target is not null && target.RoomTypeId != line.RoomTypeId;
        var warnings = new List<string>();

        if (inHouse)
        {
            if (d.Arrival != res.Arrival) throw new DomainException("The guest is in house: the arrival date cannot change.", FrontDeskErrorCodes.InvalidStatus);
            // Shorten before a move (fewer nights needed in the new room) and extend after it (the extra nights are needed there, not in the old room).
            if (d.Departure < res.Departure) await midStay.ShortenAsync(res, d.Departure, reason, ct);
            if (newRoomId is { } to)
            {
                await midStay.MoveAsync(res, line.Id, new MoveRoomRequest(to, reason, typeChanges ? d.Rate : MoveRateOption.Keep, null, Force: true), ct);
                if (target!.HousekeepingState == Domain.Rooms.HousekeepingState.Dirty) warnings.Add($"Room {target.RoomNumber} is not clean yet.");
            }
            await db.SaveChangesAsync(ct);
            if (d.Departure > res.Departure) await midStay.ExtendAsync(res, new ExtendStayRequest(d.Departure, reason), ct);
        }
        else
        {
            if (newRoomId is not null && res.Status != R.ReservationStatus.Confirmed)
                throw new DomainException("Confirm the booking before giving it a room.", FrontDeskErrorCodes.InvalidStatus);
            var reprice = typeChanges && d.Rate == MoveRateOption.Reprice;
            if (datesChange || reprice)
            {
                // The old room is given up first, so only the new one has to be free on the new dates.
                if (newRoomId is not null && oldRoomId is not null) res.AssignRoom(line.Id, null);
                await updater.ApplyAsync(res.PropertyId, res, Request(res, d, reason, reprice ? (line.Id, target!.RoomTypeId) : null), keepRooms: true, ct);
                await db.SaveChangesAsync(ct);
            }
            if (newRoomId is { } to)
                warnings.AddRange((await assigner.AssignAsync(res, line, to, reason, force: true, ct)).Warnings);
        }
        BookingService.CheckExpectedTotal(d.ExpectedTotal, res.Total);
        await db.SaveChangesAsync(ct);

        var codes = await db.RoomTypes.Where(t => t.Id == oldTypeId || t.Id == line.RoomTypeId).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        var numbers = await db.Rooms.Where(x => x.Id == oldRoomId || x.Id == line.AssignedRoomId).ToDictionaryAsync(x => x.Id, x => x.RoomNumber, ct);
        var guestId = line.Guests.FirstOrDefault(g => g.IsPrimary)?.GuestId ?? res.BookerGuestId;
        var guest = await db.Guests.Where(g => g.Id == guestId).Select(g => g.FirstName + " " + g.LastName).SingleAsync(ct);
        if (res.ActiveRooms.Count() > 1 && datesChange) warnings.Add($"This booking has {res.ActiveRooms.Count()} rooms: the new dates apply to all of them.");
        return new StayChangeResult(res.Id, res.ConfirmationNumber, guest.Trim(), oldArrival, oldDeparture, res.Arrival, res.Departure,
            oldRoomId is { } o ? numbers.GetValueOrDefault(o) : null, line.AssignedRoomId is { } n ? numbers.GetValueOrDefault(n) : null,
            codes.GetValueOrDefault(oldTypeId, "?"), codes.GetValueOrDefault(line.RoomTypeId, "?"), oldTotal, res.Total.Amount, res.Total.Amount - oldTotal,
            res.CurrencyCode, warnings);
    }

    private async Task RequireAsync(string permission, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync(permission, ct)) throw new ForbiddenAccessException(permission);
    }

    /// <summary>The booking as it stands, with only the dates and (when repricing) one line's room type changed.</summary>
    private static UpdateReservationRequest Request(R.Reservation res, StayChangeRequest d, string reason, (Guid LineId, Guid TypeId)? retype) => new()
    {
        BookerGuestId = res.BookerGuestId, Arrival = d.Arrival, Departure = d.Departure, CompanyId = res.CompanyId, SourceOfBusinessId = res.SourceOfBusinessId,
        ChannelId = res.ChannelId, BusinessSegmentId = res.BusinessSegmentId, GeographicalSegmentId = res.GeographicalSegmentId, Eta = res.Eta,
        SpecialRequests = res.SpecialRequests, Guarantee = res.Guarantee.Map<GuaranteeType>(), ExternalReference = res.ExternalReference,
        Reason = reason, Version = res.Version,
        Rooms = res.ActiveRooms.OrderBy(l => l.LineNumber).Select(l => new ReservationRoomRequest(l.Id, retype?.LineId == l.Id ? retype.Value.TypeId : l.RoomTypeId,
            l.RatePlanId, l.Adults, l.Children, l.Guests.OrderByDescending(g => g.IsPrimary).Select(g => g.GuestId).ToList())).ToList(),
    };
}

/// <summary>
/// The preview runs the real change in a transaction and rolls it back, so what the dialog shows is what saving does: same prices, same checks.
/// </summary>
internal sealed class StayChangeHandlers(StayChanger changer, ITransactionRunner tx)
    : IRequestHandler<PreviewStayChangeQuery, StayChangeResult>, IRequestHandler<ApplyStayChangeCommand, StayChangeResult>
{
    private sealed class RolledBackException(StayChangeResult result) : Exception
    {
        public StayChangeResult Result { get; } = result;
    }

    public async Task<StayChangeResult> Handle(PreviewStayChangeQuery request, CancellationToken cancellationToken)
    {
        try
        {
            return await tx.RunAsync<StayChangeResult>(async ct => throw new RolledBackException(await changer.ApplyAsync(request.ReservationId, request.Data, ct)), cancellationToken);
        }
        catch (RolledBackException done)
        {
            return done.Result;
        }
    }

    public Task<StayChangeResult> Handle(ApplyStayChangeCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(ct => changer.ApplyAsync(request.ReservationId, request.Data, ct), cancellationToken);
}
