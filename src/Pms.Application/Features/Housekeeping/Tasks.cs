using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using H = Pms.Domain.Housekeeping;
using R = Pms.Domain.Reservations;
using DomainHk = Pms.Domain.Rooms.HousekeepingState;

namespace Pms.Application.Features.Housekeeping;

// ---------- Daily generation (3a-7, 8h; approved default 4) ----------

public sealed class TaskGenerator(IPmsDbContext db, RoomStates states, IBusinessDateProvider businessDates, IDateTimeProvider clock)
{
    /// <summary>
    /// Creates the business date's missing tasks: a Departure clean for rooms due out, a StayOver for other in-house rooms (which become Dirty),
    /// turndowns and scheduled deep cleans when switched on, and a Departure clean for vacant dirty rooms with no task. Idempotent.
    /// </summary>
    public async Task<GenerateTasksResponse> GenerateAsync(Guid propertyId, CancellationToken ct)
    {
        var bd = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var rooms = await db.Rooms.Where(r => r.IsActive).ToListAsync(ct);
        var inHouse = await (from l in db.ReservationRooms
                             join res in db.Reservations on l.ReservationId equals res.Id
                             where res.Status == R.ReservationStatus.CheckedIn && !l.IsCancelled && l.AssignedRoomId != null
                             select new { RoomId = l.AssignedRoomId!.Value, ReservationId = res.Id, res.Arrival, res.Departure }).ToListAsync(ct);
        var tasks = await db.HousekeepingTasks.Where(t => t.BusinessDate == bd).ToListAsync(ct);
        var arrivals = (await RoomBoard.ArrivalsAsync(db, property, bd, null, ct)).GroupBy(a => a.RoomId).ToDictionary(g => g.Key, g => g.First());
        var outOfOrder = (await db.RoomStatusPeriods.Where(p => !p.IsCancelled && p.StartDate <= bd && p.EndDate >= bd
                && p.Status == Domain.Rooms.RoomOperationalStatus.OutOfOrder).Select(p => p.RoomId).ToListAsync(ct)).ToHashSet();
        int created = 0, converted = 0, dirtied = 0;

        H.TaskPriority Priority(Guid roomId, H.HousekeepingTaskType type)
        {
            var a = arrivals.GetValueOrDefault(roomId);
            return H.HousekeepingRules.Priority(type, a is not null, a?.Vip == true, a?.EtaUtc, clock.UtcNow);
        }

        H.HousekeepingTask? Find(Guid roomId, H.HousekeepingTaskType type) => tasks.FirstOrDefault(t => t.RoomId == roomId && t.Type == type);

        void Add(Guid roomId, H.HousekeepingTaskType type, Guid? reservationId)
        {
            var t = new H.HousekeepingTask(propertyId, roomId, bd, type, Priority(roomId, type), reservationId);
            db.HousekeepingTasks.Add(t);
            tasks.Add(t);
            created++;
        }

        foreach (var room in rooms)
        {
            var stay = inHouse.Where(s => s.RoomId == room.Id).OrderBy(s => s.Departure).FirstOrDefault();
            if (stay is not null && stay.Arrival < bd)
            {
                if (stay.Departure <= bd)
                {
                    if (Find(room.Id, H.HousekeepingTaskType.Departure) is null)
                    {
                        if (Find(room.Id, H.HousekeepingTaskType.StayOver) is { IsOpen: true } so)
                        {
                            so.ChangeType(H.HousekeepingTaskType.Departure, Priority(room.Id, H.HousekeepingTaskType.Departure));
                            converted++;
                        }
                        else if (Find(room.Id, H.HousekeepingTaskType.StayOver) is null) Add(room.Id, H.HousekeepingTaskType.Departure, stay.ReservationId);
                    }
                }
                else if (Find(room.Id, H.HousekeepingTaskType.StayOver) is null && Find(room.Id, H.HousekeepingTaskType.Departure) is null)
                {
                    Add(room.Id, H.HousekeepingTaskType.StayOver, stay.ReservationId);
                    if (room.HousekeepingState != DomainHk.Dirty)
                    {
                        await states.SetAsync(room, DomainHk.Dirty, "Stay-over", stay.ReservationId, ct);
                        dirtied++;
                    }
                }
                if (property.TurndownEnabled && stay.Departure > bd && Find(room.Id, H.HousekeepingTaskType.Turndown) is null)
                    Add(room.Id, H.HousekeepingTaskType.Turndown, stay.ReservationId);
                continue;
            }
            if (stay is not null || outOfOrder.Contains(room.Id)) continue; // arrived today, or not to be sold
            if (room.HousekeepingState == DomainHk.Dirty && !tasks.Any(t => t.RoomId == room.Id && t.IsOpen))
                Add(room.Id, Find(room.Id, H.HousekeepingTaskType.Departure) is null ? H.HousekeepingTaskType.Departure : H.HousekeepingTaskType.Reclean, null);
            if (H.HousekeepingRules.DeepCleanDue(property.DeepCleanEveryDays, room.LastDeepCleanedOn, bd) && Find(room.Id, H.HousekeepingTaskType.DeepClean) is null)
                Add(room.Id, H.HousekeepingTaskType.DeepClean, null);
        }
        await db.SaveChangesAsync(ct);
        return new GenerateTasksResponse(bd, created, converted, dirtied);
    }
}

/// <summary>Background job (every 15 minutes): generates the business date's tasks once local time passes the property's task time.</summary>
public sealed class HousekeepingJobs(IPmsDbContext db, TaskGenerator generator, IBusinessDateProvider businessDates, IDateTimeProvider clock)
{
    public async Task<int> GenerateTasksAsync(Guid propertyId, CancellationToken ct)
    {
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var bd = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var local = Domain.FrontDesk.NoShowRules.Local(clock.UtcNow, PropertyClock.Zone(property));
        if (!H.HousekeepingRules.IsGenerationDue(bd, property.HousekeepingTaskTime, local)) return 0;
        var r = await generator.GenerateAsync(propertyId, ct);
        return r.Created + r.Converted;
    }
}

public sealed record GenerateTasksCommand : IRequest<GenerateTasksResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Assign;
}

internal sealed class GenerateTasksCommandHandler(TaskGenerator generator, ICurrentUser user) : IRequestHandler<GenerateTasksCommand, GenerateTasksResponse>
{
    public Task<GenerateTasksResponse> Handle(GenerateTasksCommand request, CancellationToken cancellationToken) =>
        generator.GenerateAsync(user.RequireProperty(), cancellationToken);
}

// ---------- Views ----------

/// <summary>Turns task rows into DTOs with their room, room code, attendant name and today's arrival.</summary>
public sealed class TaskViews(IPmsDbContext db, RoomBoard board, ICurrentUser user)
{
    public async Task<List<HousekeepingTaskDto>> ToDtosAsync(IReadOnlyList<H.HousekeepingTask> tasks, CancellationToken ct)
    {
        if (tasks.Count == 0) return [];
        var propertyId = user.RequireProperty();
        var roomIds = tasks.Select(t => t.RoomId).Distinct().ToList();
        var (bd, _, rooms) = await board.LoadAsync(propertyId, roomIds, ct);
        var byRoom = rooms.ToDictionary(r => r.RoomId);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var arrivals = (await RoomBoard.ArrivalsAsync(db, property, bd, roomIds, ct)).GroupBy(a => a.RoomId).ToDictionary(g => g.Key, g => g.First());
        var userIds = tasks.Where(t => t.AssignedToUserId != null).Select(t => t.AssignedToUserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var numbers = await db.Rooms.AsNoTracking().Where(r => roomIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => new { r.RoomNumber, r.Floor }, ct);
        return tasks.Select(t =>
        {
            var r = byRoom.GetValueOrDefault(t.RoomId);
            var a = t.BusinessDate == bd ? arrivals.GetValueOrDefault(t.RoomId) : null;
            var n = numbers.GetValueOrDefault(t.RoomId);
            return new HousekeepingTaskDto(t.Id, t.RoomId, n?.RoomNumber ?? "?", n?.Floor ?? 0, r?.RoomTypeCode ?? "", t.BusinessDate, t.Type.Map<HousekeepingTaskType>(),
                t.Priority.Map<TaskPriority>(), t.Status.Map<HousekeepingTaskStatus>(), t.AssignedToUserId,
                t.AssignedToUserId is { } u ? names.GetValueOrDefault(u) : null, t.SortOrder, t.Minutes, r?.Code ?? "", r?.Occupancy == Occupancy.Occupied,
                a is not null, a?.Eta, a?.Vip == true, t.StartedAtUtc, t.FinishedAtUtc, t.Notes, t.ReservationId);
        }).ToList();
    }

    /// <summary>Open tasks first, then priority, arrival time and the attendant's order.</summary>
    public static IEnumerable<HousekeepingTaskDto> Ordered(IEnumerable<HousekeepingTaskDto> tasks) => tasks
        .OrderBy(t => t.Status is HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.InProgress or HousekeepingTaskStatus.DoNotDisturb ? 0 : 1)
        .ThenBy(t => t.SortOrder).ThenByDescending(t => t.Priority).ThenBy(t => t.ArrivalEta ?? TimeOnly.MaxValue)
        .ThenBy(t => t.RoomNumber, Domain.FrontDesk.RoomNumberComparer.Instance);
}

public sealed record GetTaskBoardQuery(DateOnly? Date) : IRequest<TaskBoardResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Read;
}

internal sealed class GetTaskBoardQueryHandler(IPmsDbContext db, TaskViews views, Attendants attendants, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<GetTaskBoardQuery, TaskBoardResponse>
{
    public async Task<TaskBoardResponse> Handle(GetTaskBoardQuery request, CancellationToken cancellationToken)
    {
        var bd = await businessDates.GetBusinessDateAsync(user.RequireProperty(), cancellationToken);
        var date = request.Date ?? bd;
        var tasks = await db.HousekeepingTasks.AsNoTracking().Where(t => t.BusinessDate == date && t.Status != H.HousekeepingTaskStatus.Cancelled)
            .ToListAsync(cancellationToken);
        var dtos = await views.ToDtosAsync(tasks, cancellationToken);
        var people = await attendants.ListAsync(cancellationToken);
        var columns = new List<AttendantColumn> { Column(null, "Unassigned", dtos.Where(t => t.AssignedToUserId is null)) };
        columns.AddRange(people.Select(p => Column(p.UserId, p.Name, dtos.Where(t => t.AssignedToUserId == p.UserId))));
        foreach (var g in dtos.Where(t => t.AssignedToUserId is { } id && people.All(p => p.UserId != id)).GroupBy(t => t.AssignedToUserId))
            columns.Add(Column(g.Key, g.First().AssignedTo ?? "?", g));
        var open = dtos.Count(t => t.Status is HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.InProgress or HousekeepingTaskStatus.DoNotDisturb);
        return new TaskBoardResponse(date, bd, columns, open, dtos.Count - open);
    }

    private static AttendantColumn Column(Guid? id, string name, IEnumerable<HousekeepingTaskDto> tasks)
    {
        var list = TaskViews.Ordered(tasks).ToList();
        var open = list.Where(t => t.Status is HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.InProgress or HousekeepingTaskStatus.DoNotDisturb).ToList();
        return new AttendantColumn(id, name, open.Count, open.Sum(t => t.Minutes), list);
    }
}

public sealed record GetTasksQuery : PagedQuery, IRequest<PagedResponse<HousekeepingTaskDto>>, IRequirePermission
{
    public DateOnly? Date { get; init; }
    public Guid? AttendantId { get; init; }
    public bool? Unassigned { get; init; }
    public HousekeepingTaskStatus? Status { get; init; }
    public HousekeepingTaskType? Type { get; init; }
    public string RequiredPermission => Permissions.Housekeeping.Read;

    public static readonly SortMap<TaskRow> Sorts = new("priority",
        SortMap<TaskRow>.Key("priority", t => t.Priority).Then(t => t.RoomNumber),
        SortMap<TaskRow>.Key("room", t => t.RoomNumber),
        SortMap<TaskRow>.Key("status", t => t.Status).Then(t => t.RoomNumber),
        SortMap<TaskRow>.Key("type", t => t.Type).Then(t => t.RoomNumber),
        SortMap<TaskRow>.Key("attendant", t => t.Attendant).Then(t => t.SortOrder));
}

public sealed class TaskRow
{
    public H.HousekeepingTask Task { get; init; } = default!;
    public string RoomNumber { get; init; } = "";
    public H.TaskPriority Priority { get; init; }
    public H.HousekeepingTaskStatus Status { get; init; }
    public H.HousekeepingTaskType Type { get; init; }
    public string? Attendant { get; init; }
    public int SortOrder { get; init; }
}

internal sealed class GetTasksQueryHandler(IPmsDbContext db, TaskViews views, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<GetTasksQuery, PagedResponse<HousekeepingTaskDto>>
{
    public async Task<PagedResponse<HousekeepingTaskDto>> Handle(GetTasksQuery request, CancellationToken cancellationToken)
    {
        var date = request.Date ?? await businessDates.GetBusinessDateAsync(user.RequireProperty(), cancellationToken);
        var q = db.HousekeepingTasks.AsNoTracking().Where(t => t.BusinessDate == date);
        if (request.AttendantId is { } a) q = q.Where(t => t.AssignedToUserId == a);
        if (request.Unassigned == true) q = q.Where(t => t.AssignedToUserId == null);
        if (request.Status is { } s) q = q.Where(t => t.Status == s.Map<H.HousekeepingTaskStatus>());
        if (request.Type is { } ty) q = q.Where(t => t.Type == ty.Map<H.HousekeepingTaskType>());
        var rows = from t in q
                   join r in db.Rooms on t.RoomId equals r.Id
                   join u in db.Users on t.AssignedToUserId equals u.Id into us
                   from u in us.DefaultIfEmpty()
                   select new TaskRow { Task = t, RoomNumber = r.RoomNumber, Priority = t.Priority, Status = t.Status, Type = t.Type,
                       Attendant = u == null ? null : u.DisplayName, SortOrder = t.SortOrder };
        if (request.Term is { } term) rows = rows.Where(r => r.RoomNumber.Contains(term));
        var page = await GetTasksQuery.Sorts.Apply(rows, request).ToPagedResultAsync(request, cancellationToken);
        var dtos = await views.ToDtosAsync(page.Items.Select(r => r.Task).ToList(), cancellationToken);
        return new PagedResponse<HousekeepingTaskDto>(dtos, page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

/// <summary>The signed-in attendant's tasks for the business date, in working order.</summary>
public sealed record GetMyTasksQuery : IRequest<IReadOnlyList<HousekeepingTaskDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Update;
}

internal sealed class GetMyTasksQueryHandler(IPmsDbContext db, TaskViews views, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<GetMyTasksQuery, IReadOnlyList<HousekeepingTaskDto>>
{
    public async Task<IReadOnlyList<HousekeepingTaskDto>> Handle(GetMyTasksQuery request, CancellationToken cancellationToken)
    {
        var me = user.UserId ?? throw new ForbiddenAccessException();
        var bd = await businessDates.GetBusinessDateAsync(user.RequireProperty(), cancellationToken);
        var tasks = await db.HousekeepingTasks.AsNoTracking()
            .Where(t => t.BusinessDate == bd && t.AssignedToUserId == me && t.Status != H.HousekeepingTaskStatus.Cancelled).ToListAsync(cancellationToken);
        return TaskViews.Ordered(await views.ToDtosAsync(tasks, cancellationToken)).ToList();
    }
}

// ---------- Supervisor actions (housekeeping.assign) ----------

public sealed record CreateTaskCommand(CreateTaskRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Assign;
}

internal sealed class CreateTaskCommandValidator : AbstractValidator<CreateTaskCommand>
{
    public CreateTaskCommandValidator()
    {
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(CreateTaskRequest.Type));
        RuleFor(x => x.Data.Priority).IsInEnum().When(x => x.Data.Priority is not null).OverridePropertyName(nameof(CreateTaskRequest.Priority));
        RuleFor(x => x.Data.Notes).MaximumLength(H.HousekeepingTask.MaxNotesLength).OverridePropertyName(nameof(CreateTaskRequest.Notes));
    }
}

internal sealed class CreateTaskCommandHandler(IPmsDbContext db, RoomStates states, Attendants attendants, IBusinessDateProvider businessDates, ICurrentUser user)
    : IRequestHandler<CreateTaskCommand, Guid>
{
    public async Task<Guid> Handle(CreateTaskCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == d.RoomId && r.IsActive, cancellationToken) ?? throw new NotFoundException("Room", d.RoomId);
        var bd = await businessDates.GetBusinessDateAsync(user.RequireProperty(), cancellationToken);
        var type = d.Type.Map<H.HousekeepingTaskType>();
        if (await db.HousekeepingTasks.AnyAsync(t => t.RoomId == room.Id && t.BusinessDate == bd && t.Type == type, cancellationToken))
            throw new ConflictException($"Room {room.RoomNumber} already has a {d.Type} task today.", "task_exists");
        if (d.AttendantId is { } a && !await attendants.IsAttendantAsync(a, cancellationToken))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(CreateTaskRequest.AttendantId), "Not an attendant of this property.")]);
        var priority = d.Priority?.Map<H.TaskPriority>() ?? await states.PriorityAsync(room, type, cancellationToken);
        var task = new H.HousekeepingTask(room.PropertyId, room.Id, bd, type, priority, null, d.Notes);
        if (d.AttendantId is not null)
            task.Assign(d.AttendantId, await db.HousekeepingTasks.CountAsync(t => t.BusinessDate == bd && t.AssignedToUserId == d.AttendantId, cancellationToken));
        db.HousekeepingTasks.Add(task);
        if (type is H.HousekeepingTaskType.Departure or H.HousekeepingTaskType.DeepClean or H.HousekeepingTaskType.Reclean && room.HousekeepingState != DomainHk.Dirty)
            await states.SetAsync(room, DomainHk.Dirty, $"{d.Type} task created", task.Id, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return task.Id;
    }
}

public sealed record AssignTaskCommand(Guid TaskId, AssignTaskRequest Data) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Assign;
}

internal sealed class AssignTaskCommandHandler(IPmsDbContext db, Attendants attendants) : IRequestHandler<AssignTaskCommand, Unit>
{
    public async Task<Unit> Handle(AssignTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await db.HousekeepingTasks.SingleOrDefaultAsync(t => t.Id == request.TaskId, cancellationToken) ?? throw new NotFoundException("Task", request.TaskId);
        var to = request.Data.AttendantId;
        if (to is { } a && !await attendants.IsAttendantAsync(a, cancellationToken))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(AssignTaskRequest.AttendantId), "Not an attendant of this property.")]);
        // Renumber the target column with the task at its new place.
        var column = await db.HousekeepingTasks.Where(t => t.BusinessDate == task.BusinessDate && t.AssignedToUserId == to && t.Id != task.Id)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAtUtc).ToListAsync(cancellationToken);
        var at = Math.Clamp(request.Data.SortOrder, 0, column.Count);
        task.Assign(to, at);
        for (var i = 0; i < column.Count; i++)
            if (column[i].IsOpen) column[i].Assign(to, i < at ? i : i + 1);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

public sealed record SetTaskPriorityCommand(Guid TaskId, TaskPriority Priority) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Assign;
}

public sealed record CancelTaskCommand(Guid TaskId) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Assign;
}

internal sealed class SupervisorTaskHandlers(IPmsDbContext db)
    : IRequestHandler<SetTaskPriorityCommand, Unit>, IRequestHandler<CancelTaskCommand, Unit>
{
    public async Task<Unit> Handle(SetTaskPriorityCommand request, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Priority)) throw new ValidationException([new FluentValidation.Results.ValidationFailure("Priority", "Unknown priority.")]);
        (await Load(request.TaskId, cancellationToken)).SetPriority(request.Priority.Map<H.TaskPriority>());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }

    public async Task<Unit> Handle(CancelTaskCommand request, CancellationToken cancellationToken)
    {
        (await Load(request.TaskId, cancellationToken)).Cancel();
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }

    private async Task<H.HousekeepingTask> Load(Guid id, CancellationToken ct) =>
        await db.HousekeepingTasks.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Task", id);
}

// ---------- Attendant actions (housekeeping.update; own tasks unless housekeeping.assign) ----------

public enum TaskAction { Start, Finish, DoNotDisturb, Skip }

public sealed record TaskActionCommand(Guid TaskId, TaskAction Action, string? Notes) : IRequest<HousekeepingTaskDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Update;
}

internal sealed class TaskActionCommandValidator : AbstractValidator<TaskActionCommand>
{
    public TaskActionCommandValidator()
    {
        RuleFor(x => x.Notes).MaximumLength(H.HousekeepingTask.MaxNotesLength);
        RuleFor(x => x.Notes).NotEmpty().When(x => x.Action == TaskAction.Skip).WithMessage("A reason is required to skip a task.");
    }
}

internal sealed class TaskActionCommandHandler(IPmsDbContext db, RoomStates states, TaskViews views, ICurrentUser user, IPermissionService permissions,
    IDateTimeProvider clock, IBusinessDateProvider businessDates) : IRequestHandler<TaskActionCommand, HousekeepingTaskDto>
{
    public async Task<HousekeepingTaskDto> Handle(TaskActionCommand request, CancellationToken cancellationToken)
    {
        var task = await db.HousekeepingTasks.SingleOrDefaultAsync(t => t.Id == request.TaskId, cancellationToken) ?? throw new NotFoundException("Task", request.TaskId);
        var me = user.UserId;
        if (task.AssignedToUserId != me && (task.AssignedToUserId is not null || request.Action != TaskAction.Start)
            && !await permissions.HasPermissionAsync(Permissions.Housekeeping.Assign, cancellationToken))
            throw ForbiddenAccessException.Because("This task is assigned to someone else.");
        var room = await db.Rooms.SingleAsync(r => r.Id == task.RoomId, cancellationToken);
        switch (request.Action)
        {
            case TaskAction.Start:
                if (task.Type == H.HousekeepingTaskType.Departure && await GuestInRoomAsync(room.Id, cancellationToken))
                    throw new ConflictException($"The guest has not checked out of room {room.RoomNumber} yet.", HousekeepingErrorCodes.GuestInRoom);
                if (task.AssignedToUserId is null && me is not null)
                    task.Assign(me, await db.HousekeepingTasks.CountAsync(t => t.BusinessDate == task.BusinessDate && t.AssignedToUserId == me, cancellationToken));
                task.Start(me, clock.UtcNow);
                break;
            case TaskAction.Finish:
                task.Finish(me, clock.UtcNow, request.Notes);
                if (task.Type != H.HousekeepingTaskType.Turndown)
                    await states.SetAsync(room, DomainHk.Clean, $"{task.Type} clean finished", task.Id, cancellationToken);
                if (task.Type == H.HousekeepingTaskType.DeepClean)
                    room.RecordDeepClean(await businessDates.GetBusinessDateAsync(room.PropertyId, cancellationToken));
                break;
            case TaskAction.DoNotDisturb:
                task.MarkDoNotDisturb(request.Notes);
                break;
            case TaskAction.Skip:
                task.Skip(request.Notes!);
                break;
        }
        await db.SaveChangesAsync(cancellationToken);
        return (await views.ToDtosAsync([task], cancellationToken))[0];
    }

    private Task<bool> GuestInRoomAsync(Guid roomId, CancellationToken ct) =>
        (from l in db.ReservationRooms
         join res in db.Reservations on l.ReservationId equals res.Id
         where l.AssignedRoomId == roomId && !l.IsCancelled && res.Status == R.ReservationStatus.CheckedIn
         select l.Id).AnyAsync(ct);
}

// ---------- Inspections (3a-8) ----------

public sealed record GetInspectionQueueQuery : IRequest<IReadOnlyList<InspectionQueueItem>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Inspect;
}

internal sealed class GetInspectionQueueQueryHandler(IPmsDbContext db, RoomBoard board, ICurrentUser user)
    : IRequestHandler<GetInspectionQueueQuery, IReadOnlyList<InspectionQueueItem>>
{
    private static readonly H.HousekeepingTaskType[] Inspected = [H.HousekeepingTaskType.Departure, H.HousekeepingTaskType.DeepClean, H.HousekeepingTaskType.Reclean];

    public async Task<IReadOnlyList<InspectionQueueItem>> Handle(GetInspectionQueueQuery request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var (bd, _, rooms) = await board.LoadAsync(propertyId, null, cancellationToken);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, cancellationToken);
        var done = await db.HousekeepingTasks.AsNoTracking()
            .Where(t => t.BusinessDate == bd && t.Status == H.HousekeepingTaskStatus.Done && Inspected.Contains(t.Type)).ToListAsync(cancellationToken);
        var byHand = await db.RoomStatusEvents.AsNoTracking()
            .Where(e => e.BusinessDate == bd && e.Dimension == H.RoomStatusDimension.Housekeeping && e.To == nameof(DomainHk.Clean) && e.Cause == HousekeepingRules.ByHand)
            .Select(e => e.RoomId).Distinct().ToListAsync(cancellationToken);
        var arrivals = (await RoomBoard.ArrivalsAsync(db, property, bd, null, cancellationToken)).GroupBy(a => a.RoomId).ToDictionary(g => g.Key, g => g.First());
        var cleanerIds = done.Select(t => t.CleanedBy).Where(id => id != null).Select(id => id!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => cleanerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);

        var items = new List<InspectionQueueItem>();
        foreach (var r in rooms.Where(r => r.Housekeeping == Contracts.FrontDesk.HousekeepingState.Clean))
        {
            var task = done.Where(t => t.RoomId == r.RoomId).OrderByDescending(t => t.FinishedAtUtc).FirstOrDefault();
            if (task is null && !byHand.Contains(r.RoomId)) continue;
            var a = arrivals.GetValueOrDefault(r.RoomId);
            items.Add(new InspectionQueueItem(r.RoomId, r.RoomNumber, r.Floor, r.RoomTypeCode, task?.Id, task?.Type.Map<HousekeepingTaskType>(),
                task?.CleanedBy is { } c ? names.GetValueOrDefault(c) : null, task?.CleanedBy, task?.FinishedAtUtc, a is not null, a?.Vip == true, r.Code));
        }
        return items.OrderByDescending(i => i.VipArrival).ThenByDescending(i => i.ArrivalToday).ThenBy(i => i.FinishedAtUtc ?? DateTime.MaxValue)
            .ThenBy(i => i.RoomNumber, Domain.FrontDesk.RoomNumberComparer.Instance).ToList();
    }
}

public sealed record InspectRoomCommand(InspectRequest Data) : IRequest<InspectResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.Inspect;
}

internal sealed class InspectRoomCommandValidator : AbstractValidator<InspectRoomCommand>
{
    public InspectRoomCommandValidator() =>
        RuleFor(x => x.Data.Notes).NotEmpty().When(x => !x.Data.Passed).WithMessage("Notes are required when a room fails inspection.")
            .MaximumLength(H.HousekeepingTask.MaxNotesLength).OverridePropertyName(nameof(InspectRequest.Notes));
}

internal sealed class InspectRoomCommandHandler(IPmsDbContext db, RoomStates states, ICurrentUser user, IDateTimeProvider clock,
    IBusinessDateProvider businessDates) : IRequestHandler<InspectRoomCommand, InspectResponse>
{
    public async Task<InspectResponse> Handle(InspectRoomCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == d.RoomId, cancellationToken) ?? throw new NotFoundException("Room", d.RoomId);
        var bd = await businessDates.GetBusinessDateAsync(room.PropertyId, cancellationToken);
        H.HousekeepingTask? task = null;
        if (d.TaskId is { } tid)
        {
            task = await db.HousekeepingTasks.SingleOrDefaultAsync(t => t.Id == tid && t.RoomId == room.Id, cancellationToken) ?? throw new NotFoundException("Task", tid);
            if (task.CleanedBy is { } cleaner && cleaner == user.UserId)
                throw new ConflictException("You cleaned this room: another supervisor must inspect it.", HousekeepingErrorCodes.SelfInspection);
            task.RecordInspection(d.Passed);
        }
        else if (room.HousekeepingState != DomainHk.Clean)
            throw new DomainException($"Room {room.RoomNumber} is {room.HousekeepingState}: only a clean room can be inspected.", "room_not_clean");

        var inspection = new H.HousekeepingInspection(room.PropertyId, room.Id, task?.Id, d.Passed, d.Notes, user.UserId, clock.UtcNow, bd);
        db.HousekeepingInspections.Add(inspection);
        Guid? reclean = null;
        if (d.Passed) await states.SetAsync(room, DomainHk.Inspected, "Inspection passed", inspection.Id, cancellationToken);
        else
        {
            await states.SetAsync(room, DomainHk.Dirty, "Inspection failed", inspection.Id, cancellationToken);
            var existing = await db.HousekeepingTasks.SingleOrDefaultAsync(t => t.RoomId == room.Id && t.BusinessDate == bd
                                                                            && t.Type == H.HousekeepingTaskType.Reclean, cancellationToken);
            var note = $"Failed inspection: {d.Notes!.Trim()}";
            if (existing is null)
            {
                var t = new H.HousekeepingTask(room.PropertyId, room.Id, bd, H.HousekeepingTaskType.Reclean, H.TaskPriority.High, task?.ReservationId, note);
                if (task?.CleanedBy is { } who) t.Assign(who, 0);
                db.HousekeepingTasks.Add(t);
                reclean = t.Id;
            }
            else
            {
                if (existing.Status == H.HousekeepingTaskStatus.Failed) existing.Reopen(note);
                reclean = existing.Id;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        return new InspectResponse(inspection.Id, room.HousekeepingState.Map<Contracts.FrontDesk.HousekeepingState>(), reclean);
    }
}
