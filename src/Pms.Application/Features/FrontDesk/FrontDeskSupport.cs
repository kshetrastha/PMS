using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Property = Pms.Domain.Properties.Property;
using Room = Pms.Domain.Rooms.Room;
using RoomOperationalStatus = Pms.Domain.Rooms.RoomOperationalStatus;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

public static class FrontDeskErrorCodes
{
    public const string RoomUnavailable = "room_unavailable";
    public const string RoomNotReady = "room_not_ready";
    public const string RoomNotAssigned = "room_not_assigned";
    public const string NotArrivalDate = "not_arrival_date";
    public const string TooEarly = "too_early";
    public const string IdRequired = "id_required";
    public const string GuaranteeRequired = "guarantee_required";
    public const string BalanceDue = "balance_due";
    public const string InvalidStatus = "invalid_status_transition";
}

/// <summary>
/// Several failed checks at once (check-in pre-checks, balances due at check-out). The status and error code are the first failure's;
/// <see cref="Errors"/> lists every failure by its code, like validation errors, so a screen can show them all.
/// </summary>
public sealed class PreCheckFailedException(int status, string code, string message, IReadOnlyDictionary<string, string[]> errors)
    : DomainException(message, code)
{
    public int Status { get; } = status;
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;

    public static PreCheckFailedException From(IReadOnlyList<PreCheckItem> failed)
    {
        var first = failed[0];
        var status = first.Code is FrontDeskErrorCodes.RoomUnavailable or FrontDeskErrorCodes.BalanceDue ? 409 : 422;
        return new PreCheckFailedException(status, first.Code, string.Join(" ", failed.Select(f => f.Message)),
            failed.GroupBy(f => f.Code).ToDictionary(g => g.Key, g => g.Select(f => f.Message ?? f.Title).ToArray()));
    }
}

/// <summary>The Phase 7 hook named in the brief: what housekeeping hears when a room is taken or left. Phase 6 only writes the housekeeping state.</summary>
public interface IRoomStatusHook
{
    Task OnCheckedInAsync(Guid roomId, CancellationToken cancellationToken);
    Task OnCheckedOutAsync(Guid roomId, CancellationToken cancellationToken);
}

/// <summary>Renders the registration card (Phase 6) with the same small PDF writer as invoices.</summary>
public interface IFrontDeskPdfRenderer
{
    byte[] RenderRegistrationCard(RegistrationCard card);
}

public sealed record RegistrationCardGuest(string Name, string? Address, string? Nationality, string? Document);

public sealed record RegistrationCard(string PropertyName, string? PropertyAddress, string? PropertyPhone, string ConfirmationNumber, DateOnly Arrival,
    DateOnly Departure, int Nights, string Rooms, string Rate, IReadOnlyList<RegistrationCardGuest> Guests, string? Company, string? Terms, DateTime PrintedAtLocal);

/// <summary>One physical room as the desk sees it tonight.</summary>
public sealed record DeskRoom(Room Room, string TypeCode, int TypeRank, bool Occupied, Guid? OccupiedByReservationId, bool OutOfOrder,
    bool OutOfService, string? StatusReason, bool InspectionRequired = false)
{
    public bool Ready => Domain.Housekeeping.RoomStatusCode.IsReady(Occupied ? Domain.Housekeeping.Occupancy.Occupied : Domain.Housekeeping.Occupancy.Vacant,
        Room.HousekeepingState, OutOfOrder ? RoomOperationalStatus.OutOfOrder : OutOfService ? RoomOperationalStatus.OutOfService : RoomOperationalStatus.InService,
        InspectionRequired);
}

/// <summary>Rooms with their derived occupancy and operational status, and the overlap checks of room assignment.</summary>
public sealed class DeskRooms(IPmsDbContext db)
{
    /// <summary>Active rooms with occupancy (a CheckedIn line holds them) and out-of-order/-of-service status over [from, to] (inclusive nights).</summary>
    public async Task<List<DeskRoom>> LoadAsync(DateOnly from, DateOnly to, CancellationToken ct, IReadOnlyCollection<Guid>? roomIds = null)
    {
        var rooms = await db.Rooms.Include(r => r.Attributes).Where(r => r.IsActive && (roomIds == null || roomIds.Contains(r.Id))).ToListAsync(ct);
        var types = await db.RoomTypes.OrderBy(t => t.SortOrder).ThenBy(t => t.Code).Select(t => new { t.Id, t.Code }).ToListAsync(ct);
        var rank = types.Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var code = types.ToDictionary(t => t.Id, t => t.Code);
        var ids = rooms.Select(r => r.Id).ToList();
        var occupied = await (from l in db.ReservationRooms
                              join res in db.Reservations on l.ReservationId equals res.Id
                              where res.Status == R.ReservationStatus.CheckedIn && !l.IsCancelled && l.AssignedRoomId != null && ids.Contains(l.AssignedRoomId.Value)
                              select new { RoomId = l.AssignedRoomId!.Value, res.Id }).ToListAsync(ct);
        var periods = await db.RoomStatusPeriods.Where(p => ids.Contains(p.RoomId) && !p.IsCancelled && p.StartDate <= to && p.EndDate >= from)
            .ToListAsync(ct);
        var inspection = rooms.Count > 0 && await db.Properties.Where(p => p.Id == rooms[0].PropertyId).Select(p => p.InspectionRequired).SingleAsync(ct);
        return rooms.Select(r =>
        {
            var occ = occupied.FirstOrDefault(o => o.RoomId == r.Id);
            var mine = periods.Where(p => p.RoomId == r.Id).ToList();
            var ooo = mine.FirstOrDefault(p => p.Status == RoomOperationalStatus.OutOfOrder);
            var oos = mine.FirstOrDefault(p => p.Status == RoomOperationalStatus.OutOfService);
            return new DeskRoom(r, code.GetValueOrDefault(r.RoomTypeId, "?"), rank.GetValueOrDefault(r.RoomTypeId), occ is not null, occ?.Id,
                ooo is not null, oos is not null, (ooo ?? oos)?.Reason, inspection);
        }).ToList();
    }

    /// <summary>Rooms already given to another live line whose stay overlaps [arrival, departure).</summary>
    public async Task<HashSet<Guid>> TakenAsync(DateOnly arrival, DateOnly departure, Guid? exceptLineId, CancellationToken ct) =>
        (await (from l in db.ReservationRooms
                join res in db.Reservations on l.ReservationId equals res.Id
                where l.AssignedRoomId != null && !l.IsCancelled && l.Id != exceptLineId
                      && (res.Status == R.ReservationStatus.Confirmed || res.Status == R.ReservationStatus.CheckedIn)
                      && res.Arrival < departure && res.Departure > arrival
                select l.AssignedRoomId!.Value).ToListAsync(ct)).ToHashSet();
}

// ---------- Settings ----------

public sealed record GetFrontDeskSettingsQuery : IRequest<FrontDeskSettings>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.Read;
}

public sealed record UpdateFrontDeskSettingsCommand(UpdateFrontDeskSettingsRequest Data) : IRequest<FrontDeskSettings>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

internal sealed class UpdateFrontDeskSettingsCommandValidator : AbstractValidator<UpdateFrontDeskSettingsCommand>
{
    public UpdateFrontDeskSettingsCommandValidator()
    {
        RuleFor(x => x.Data.IdRequirement).IsInEnum().OverridePropertyName(nameof(UpdateFrontDeskSettingsRequest.IdRequirement));
        RuleFor(x => x.Data.IncidentalHoldPerNight).InclusiveBetween(0m, 100_000m).OverridePropertyName(nameof(UpdateFrontDeskSettingsRequest.IncidentalHoldPerNight));
        RuleFor(x => x.Data.BalanceAlertThreshold).InclusiveBetween(0m, 10_000_000m).OverridePropertyName(nameof(UpdateFrontDeskSettingsRequest.BalanceAlertThreshold));
        RuleFor(x => x.Data.RegistrationTerms).MaximumLength(Property.MaxRegistrationTermsLength)
            .OverridePropertyName(nameof(UpdateFrontDeskSettingsRequest.RegistrationTerms));
    }
}

internal sealed class FrontDeskSettingsHandlers(IPmsDbContext db, ICurrentUser user)
    : IRequestHandler<GetFrontDeskSettingsQuery, FrontDeskSettings>, IRequestHandler<UpdateFrontDeskSettingsCommand, FrontDeskSettings>
{
    public async Task<FrontDeskSettings> Handle(GetFrontDeskSettingsQuery request, CancellationToken cancellationToken) =>
        Map(await Load(cancellationToken));

    public async Task<FrontDeskSettings> Handle(UpdateFrontDeskSettingsCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var p = await Load(cancellationToken);
        p.SetFrontDeskSettings(d.NoShowCutoffTime, d.AutoAssignTime, d.IdRequirement.Map<Pms.Domain.Properties.IdRequirement>(), d.RequireIdScan,
            d.AllowEarlyCheckIn, d.IncidentalHoldPerNight, d.RegistrationTerms, d.BalanceAlertThreshold);
        await db.SaveChangesAsync(cancellationToken);
        return Map(p);
    }

    private async Task<Property> Load(CancellationToken ct)
    {
        var id = user.RequireProperty();
        return await db.Properties.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Property", id);
    }

    internal static FrontDeskSettings Map(Property p) => new(p.NoShowCutoffTime, p.AutoAssignTime, p.IdRequirement.Map<IdRequirement>(),
        p.RequireIdScan, p.AllowEarlyCheckIn, p.IncidentalHoldPerNight, p.RegistrationTerms, p.BalanceAlertThreshold, p.CheckInTime, p.TimeZoneId,
        p.CurrencyCode);
}

// ---------- Housekeeping state (until the Housekeeping phase) ----------

public sealed record SetHousekeepingStateCommand(Guid RoomId, HousekeepingState State) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Update;
}

internal sealed class SetHousekeepingStateCommandValidator : AbstractValidator<SetHousekeepingStateCommand>
{
    public SetHousekeepingStateCommandValidator() => RuleFor(x => x.State).IsInEnum();
}

internal sealed class SetHousekeepingStateCommandHandler(Housekeeping.SetHousekeepingStateByHand byHand) : IRequestHandler<SetHousekeepingStateCommand, Unit>
{
    public async Task<Unit> Handle(SetHousekeepingStateCommand request, CancellationToken cancellationToken)
    {
        await byHand.SetAsync(request.RoomId, request.State, cancellationToken);
        return Unit.Value;
    }
}

internal static class PropertyClock
{
    public static TimeZoneInfo Zone(Property p)
    {
        return Pms.Domain.Common.LocalTime.Zone(p.TimeZoneId); // an unknown zone is an error (Phase 10, T2), never UTC
    }
}
