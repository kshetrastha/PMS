using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Security;
using H = Pms.Domain.Housekeeping;

namespace Pms.Application.Features.Housekeeping;

// ---------- Room status board (3a) ----------

public sealed record GetRoomBoardQuery(RoomBoardQuery Filter) : IRequest<RoomBoardResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Read;
}

internal sealed class GetRoomBoardQueryHandler(RoomBoard board, ICurrentUser user) : IRequestHandler<GetRoomBoardQuery, RoomBoardResponse>
{
    public async Task<RoomBoardResponse> Handle(GetRoomBoardQuery request, CancellationToken cancellationToken)
    {
        var (bd, inspection, rooms) = await board.LoadAsync(user.RequireProperty(), null, cancellationToken);
        var counts = rooms.GroupBy(r => r.Code).ToDictionary(g => g.Key, g => g.Count());
        var f = request.Filter;
        IEnumerable<RoomStatusDto> shown = rooms;
        if (f.Floor is { } floor) shown = shown.Where(r => r.Floor == floor);
        if (f.RoomTypeId is { } type) shown = shown.Where(r => r.RoomTypeId == type);
        if (f.Occupancy is { } occ) shown = shown.Where(r => r.Occupancy == occ);
        if (f.Housekeeping is { } hk) shown = shown.Where(r => r.Housekeeping == hk);
        if (f.Operational is { } op) shown = shown.Where(r => r.Operational == op);
        shown = f.Flag?.ToLowerInvariant() switch
        {
            "dueout" => shown.Where(r => r.DueOut),
            "arriving" => shown.Where(r => r.Arriving),
            "dnd" => shown.Where(r => r.DoNotDisturb),
            "ticket" => shown.Where(r => r.OpenTicket),
            "ready" => shown.Where(r => r.Ready),
            _ => shown,
        };
        return new RoomBoardResponse(bd, inspection, shown.ToList(), counts);
    }
}

public sealed record GetRoomStatusHistoryQuery(Guid RoomId) : PagedQuery, IRequest<PagedResponse<RoomStatusEventDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Read;

    public static readonly SortMap<H.RoomStatusEvent> Sorts = new("at", SortMap<H.RoomStatusEvent>.Key("at", e => e.AtUtc));
}

internal sealed class GetRoomStatusHistoryQueryHandler(IPmsDbContext db) : IRequestHandler<GetRoomStatusHistoryQuery, PagedResponse<RoomStatusEventDto>>
{
    public async Task<PagedResponse<RoomStatusEventDto>> Handle(GetRoomStatusHistoryQuery request, CancellationToken cancellationToken)
    {
        if (!await db.Rooms.AnyAsync(r => r.Id == request.RoomId, cancellationToken)) throw new NotFoundException("Room", request.RoomId);
        var q = request with { SortDir = request.SortDir ?? "desc" };
        var page = await GetRoomStatusHistoryQuery.Sorts.Apply(db.RoomStatusEvents.AsNoTracking().Where(e => e.RoomId == request.RoomId), q)
            .ToPagedResultAsync(q, cancellationToken);
        var userIds = page.Items.Where(e => e.UserId != null).Select(e => e.UserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        return page.Map(e => new RoomStatusEventDto(e.Id, e.Dimension.ToString(), e.From, e.To, e.Cause,
            e.UserId is { } u ? names.GetValueOrDefault(u) : null, e.AtUtc, e.BusinessDate));
    }
}

/// <summary>Sets a room Clean, Dirty or Inspected by hand (board, Phase 6 endpoint); written to the room's status history.</summary>
internal sealed class SetHousekeepingStateByHand(IPmsDbContext db, RoomStates states)
{
    public async Task SetAsync(Guid roomId, HousekeepingState state, CancellationToken ct)
    {
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == roomId, ct) ?? throw new NotFoundException("Room", roomId);
        await states.SetAsync(room, state.Map<Domain.Rooms.HousekeepingState>(), HousekeepingRules.ByHand, null, ct);
        await db.SaveChangesAsync(ct);
    }
}

internal static class HousekeepingRules
{
    public const string ByHand = "Set by hand";
}

// ---------- Settings ----------

public sealed record GetHousekeepingSettingsQuery : IRequest<HousekeepingSettings>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Read;
}

public sealed record UpdateHousekeepingSettingsCommand(UpdateHousekeepingSettingsRequest Data) : IRequest<HousekeepingSettings>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

internal sealed class UpdateHousekeepingSettingsCommandValidator : AbstractValidator<UpdateHousekeepingSettingsCommand>
{
    public UpdateHousekeepingSettingsCommandValidator()
    {
        RuleFor(x => x.Data.DeepCleanEveryDays).InclusiveBetween(0, 365).OverridePropertyName(nameof(UpdateHousekeepingSettingsRequest.DeepCleanEveryDays));
        RuleFor(x => x.Data.LateCheckOutGraceMinutes).InclusiveBetween(0, 240).OverridePropertyName(nameof(UpdateHousekeepingSettingsRequest.LateCheckOutGraceMinutes));
        RuleFor(x => x.Data.EarlyCheckInGraceMinutes).InclusiveBetween(0, 240).OverridePropertyName(nameof(UpdateHousekeepingSettingsRequest.EarlyCheckInGraceMinutes));
        RuleFor(x => x.Data.LateCheckOutHalfPercent).InclusiveBetween(0m, 100m).OverridePropertyName(nameof(UpdateHousekeepingSettingsRequest.LateCheckOutHalfPercent));
        RuleFor(x => x.Data.EarlyCheckInHalfPercent).InclusiveBetween(0m, 100m).OverridePropertyName(nameof(UpdateHousekeepingSettingsRequest.EarlyCheckInHalfPercent));
    }
}

internal sealed class HousekeepingSettingsHandlers(IPmsDbContext db, ICurrentUser user)
    : IRequestHandler<GetHousekeepingSettingsQuery, HousekeepingSettings>, IRequestHandler<UpdateHousekeepingSettingsCommand, HousekeepingSettings>
{
    public async Task<HousekeepingSettings> Handle(GetHousekeepingSettingsQuery request, CancellationToken cancellationToken) =>
        Map(await db.Properties.AsNoTracking().SingleAsync(p => p.Id == user.RequireProperty(), cancellationToken));

    public async Task<HousekeepingSettings> Handle(UpdateHousekeepingSettingsCommand request, CancellationToken cancellationToken)
    {
        var p = await db.Properties.SingleAsync(x => x.Id == user.RequireProperty(), cancellationToken);
        var d = request.Data;
        p.SetHousekeepingSettings(d.HousekeepingTaskTime, d.TurndownEnabled, d.TurndownTime, d.DeepCleanEveryDays, d.InspectionRequired,
            d.LateCheckOutGraceMinutes, d.LateCheckOutFullNightAfter, d.LateCheckOutHalfPercent, d.EarlyCheckInFeeEnabled, d.EarlyCheckInGraceMinutes,
            d.EarlyCheckInFullNightBefore, d.EarlyCheckInHalfPercent, d.LateCheckOutFeeEnabled);
        await db.SaveChangesAsync(cancellationToken);
        return Map(p);
    }

    private static HousekeepingSettings Map(Domain.Properties.Property p) => new(p.HousekeepingTaskTime, p.TurndownEnabled, p.TurndownTime,
        p.DeepCleanEveryDays, p.InspectionRequired, p.LateCheckOutGraceMinutes, p.LateCheckOutFullNightAfter, p.LateCheckOutHalfPercent,
        p.EarlyCheckInFeeEnabled, p.EarlyCheckInGraceMinutes, p.EarlyCheckInFullNightBefore, p.EarlyCheckInHalfPercent, p.CheckInTime, p.CheckOutTime,
        p.TimeZoneId, p.LateCheckOutFeeEnabled);
}

// ---------- Attendants ----------

public sealed record GetAttendantsQuery : IRequest<IReadOnlyList<AttendantDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Assign;
}

internal sealed class GetAttendantsQueryHandler(Attendants attendants) : IRequestHandler<GetAttendantsQuery, IReadOnlyList<AttendantDto>>
{
    public async Task<IReadOnlyList<AttendantDto>> Handle(GetAttendantsQuery request, CancellationToken cancellationToken) =>
        await attendants.ListAsync(cancellationToken);
}

/// <summary>Attendants: active users with access to the property who hold housekeeping.update through a role.</summary>
public sealed class Attendants(IPmsDbContext db, ICurrentUser user)
{
    public async Task<List<AttendantDto>> ListAsync(CancellationToken ct)
    {
        var propertyId = user.RequireProperty();
        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.HasAllProperties || db.UserPropertyAccess.Any(a => a.UserId == u.Id && a.PropertyId == propertyId)))
            .Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id &&
                db.RolePermissions.Any(rp => rp.RoleId == ur.RoleId && rp.PermissionName == Permissions.Housekeeping.Update)))
            .OrderBy(u => u.DisplayName).Select(u => new AttendantDto(u.Id, u.DisplayName, u.UserName)).ToListAsync(ct);
    }

    public async Task<bool> IsAttendantAsync(Guid userId, CancellationToken ct) => (await ListAsync(ct)).Any(a => a.UserId == userId);
}
