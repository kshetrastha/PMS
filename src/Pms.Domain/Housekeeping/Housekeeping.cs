using Pms.Domain.Common;
using Pms.Domain.Rooms;

namespace Pms.Domain.Housekeeping;

public enum HousekeepingTaskType { Departure = 0, StayOver = 1, Turndown = 2, DeepClean = 3, Reclean = 4 }

public enum TaskPriority { Low = 0, Normal = 1, High = 2, Urgent = 3 }

public enum HousekeepingTaskStatus { Pending = 0, InProgress = 1, Done = 2, Inspected = 3, Failed = 4, DoNotDisturb = 5, Skipped = 6, Cancelled = 7 }

/// <summary>One cleaning job for one room on one business date (doc 3(a)-7, 8(h)). Unique per room, date and type.</summary>
public class HousekeepingTask : BaseEntity, IPropertyScoped
{
    public const int MaxNotesLength = 1000;

    private HousekeepingTask() { }

    public HousekeepingTask(Guid propertyId, Guid roomId, DateOnly businessDate, HousekeepingTaskType type, TaskPriority priority, Guid? reservationId,
        string? notes = null)
    {
        if (!Enum.IsDefined(type) || !Enum.IsDefined(priority)) throw new DomainException("Unknown task type or priority.");
        PropertyId = propertyId;
        RoomId = roomId;
        BusinessDate = businessDate;
        Type = type;
        Priority = priority;
        ReservationId = reservationId;
        Minutes = HousekeepingRules.Minutes(type);
        Notes = Clip(notes);
    }

    public Guid PropertyId { get; private set; }
    public Guid RoomId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public HousekeepingTaskType Type { get; private set; }
    public TaskPriority Priority { get; private set; }
    public Guid? AssignedToUserId { get; private set; }
    public int SortOrder { get; private set; }
    public HousekeepingTaskStatus Status { get; private set; }
    public Guid? ReservationId { get; private set; }
    public int Minutes { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public Guid? StartedBy { get; private set; }
    public DateTime? FinishedAtUtc { get; private set; }
    public Guid? FinishedBy { get; private set; }
    public string? Notes { get; private set; }

    public bool IsOpen => Status is HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.InProgress or HousekeepingTaskStatus.DoNotDisturb;

    /// <summary>Who cleaned the room: the finisher, else the assignee.</summary>
    public Guid? CleanedBy => FinishedBy ?? AssignedToUserId;

    private static string? Clip(string? notes)
    {
        var n = Text.Clean(notes);
        if (n?.Length > MaxNotesLength) throw new DomainException($"Notes can be at most {MaxNotesLength} characters.");
        return n;
    }

    public void Assign(Guid? userId, int sortOrder)
    {
        if (!IsOpen) throw new DomainException($"A {Status} task cannot be reassigned.", "task_closed");
        AssignedToUserId = userId;
        SortOrder = Math.Max(0, sortOrder);
    }

    public void SetPriority(TaskPriority priority)
    {
        if (!Enum.IsDefined(priority)) throw new DomainException("Unknown priority.");
        Priority = priority;
    }

    public void Start(Guid? by, DateTime nowUtc)
    {
        if (Status is not (HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.DoNotDisturb))
            throw new DomainException($"A {Status} task cannot be started.", "invalid_task_transition");
        Status = HousekeepingTaskStatus.InProgress;
        StartedAtUtc = nowUtc;
        StartedBy = by;
    }

    public void Finish(Guid? by, DateTime nowUtc, string? notes)
    {
        if (Status != HousekeepingTaskStatus.InProgress) throw new DomainException("Only a task in progress can be finished.", "invalid_task_transition");
        Status = HousekeepingTaskStatus.Done;
        FinishedAtUtc = nowUtc;
        FinishedBy = by;
        if (Text.Clean(notes) is { } n) Notes = Clip(Notes is null ? n : $"{Notes}\n{n}");
    }

    public void MarkDoNotDisturb(string? notes)
    {
        if (Status is not (HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.InProgress or HousekeepingTaskStatus.DoNotDisturb))
            throw new DomainException($"A {Status} task cannot be marked Do not disturb.", "invalid_task_transition");
        Status = HousekeepingTaskStatus.DoNotDisturb;
        if (Text.Clean(notes) is { } n) Notes = Clip(Notes is null ? n : $"{Notes}\n{n}");
    }

    public void Skip(string reason)
    {
        if (!IsOpen) throw new DomainException($"A {Status} task cannot be skipped.", "invalid_task_transition");
        var r = Text.Clean(reason) ?? throw new DomainException("A reason is required to skip a task.");
        Status = HousekeepingTaskStatus.Skipped;
        Notes = Clip(Notes is null ? r : $"{Notes}\n{r}");
    }

    public void Cancel()
    {
        if (!IsOpen) throw new DomainException($"A {Status} task cannot be cancelled.", "invalid_task_transition");
        Status = HousekeepingTaskStatus.Cancelled;
    }

    /// <summary>The stay-over became a departure (early check-out) or the reverse: the open task follows the room.</summary>
    public void ChangeType(HousekeepingTaskType type, TaskPriority priority)
    {
        if (!IsOpen) return;
        Type = type;
        Minutes = HousekeepingRules.Minutes(type);
        Priority = priority;
    }

    public void RecordInspection(bool passed)
    {
        if (Status != HousekeepingTaskStatus.Done) throw new DomainException("Only a finished task can be inspected.", "invalid_task_transition");
        Status = passed ? HousekeepingTaskStatus.Inspected : HousekeepingTaskStatus.Failed;
    }

    /// <summary>A failed re-clean goes back to the same attendant (a room can fail inspection more than once a day).</summary>
    public void Reopen(string notes)
    {
        if (Status != HousekeepingTaskStatus.Failed) throw new DomainException("Only a failed task can be reopened.", "invalid_task_transition");
        Status = HousekeepingTaskStatus.Pending;
        StartedAtUtc = null;
        StartedBy = null;
        FinishedAtUtc = null;
        FinishedBy = null;
        Priority = TaskPriority.High;
        Notes = Clip(Notes is null ? notes : $"{Notes}\n{notes}");
    }
}

/// <summary>A supervisor's sign-off of a room (doc 3(a)-8). Insert-only.</summary>
public class HousekeepingInspection : BaseEntity, IPropertyScoped
{
    private HousekeepingInspection() { }

    public HousekeepingInspection(Guid propertyId, Guid roomId, Guid? taskId, bool passed, string? notes, Guid? inspectedBy, DateTime atUtc, DateOnly businessDate)
    {
        var n = Text.Clean(notes);
        if (!passed && n is null) throw new DomainException("Notes are required when a room fails inspection.");
        if (n?.Length > HousekeepingTask.MaxNotesLength) throw new DomainException($"Notes can be at most {HousekeepingTask.MaxNotesLength} characters.");
        PropertyId = propertyId;
        RoomId = roomId;
        TaskId = taskId;
        Passed = passed;
        Notes = n;
        InspectedBy = inspectedBy;
        InspectedAtUtc = atUtc;
        BusinessDate = businessDate;
    }

    public Guid PropertyId { get; private set; }
    public Guid RoomId { get; private set; }
    public Guid? TaskId { get; private set; }
    public bool Passed { get; private set; }
    public string? Notes { get; private set; }
    public Guid? InspectedBy { get; private set; }
    public DateTime InspectedAtUtc { get; private set; }
    public DateOnly BusinessDate { get; private set; }
}

public enum RoomStatusDimension { Housekeeping = 0, Operational = 1, Occupancy = 2 }

/// <summary>One change of one room status dimension: what, from, to, why and who. Insert-only (approved default 1).</summary>
public class RoomStatusEvent : BaseEntity, IPropertyScoped
{
    private RoomStatusEvent() { }

    public RoomStatusEvent(Guid propertyId, Guid roomId, RoomStatusDimension dimension, string? from, string to, string cause, Guid? referenceId,
        Guid? userId, DateTime atUtc, DateOnly businessDate)
    {
        PropertyId = propertyId;
        RoomId = roomId;
        Dimension = dimension;
        From = from;
        To = to;
        Cause = cause.Length > 200 ? cause[..200] : cause;
        ReferenceId = referenceId;
        UserId = userId;
        AtUtc = atUtc;
        BusinessDate = businessDate;
    }

    public Guid PropertyId { get; private set; }
    public Guid RoomId { get; private set; }
    public RoomStatusDimension Dimension { get; private set; }
    public string? From { get; private set; }
    public string To { get; private set; } = default!;
    public string Cause { get; private set; } = default!;
    public Guid? ReferenceId { get; private set; }
    public Guid? UserId { get; private set; }
    public DateTime AtUtc { get; private set; }
    public DateOnly BusinessDate { get; private set; }
}

// ---------- Maintenance (doc 3(a)-9, 8(h)) ----------

public enum MaintenanceCategory { Plumbing = 0, Electrical = 1, AirConditioning = 2, Furniture = 3, Appliance = 4, Safety = 5, Cleaning = 6, Other = 7 }

public enum MaintenanceStatus { Open = 0, InProgress = 1, OnHold = 2, Resolved = 3, Closed = 4, Cancelled = 5 }

public class MaintenanceTicket : BaseEntity, IPropertyScoped
{
    public const int MaxDescriptionLength = 2000;
    public const int MaxAreaLength = 120;
    public const int MaxPhotos = 6;
    public const int MaxPhotoBytes = 5 * 1024 * 1024;

    private MaintenanceTicket() { }

    public MaintenanceTicket(Guid propertyId, string number, Guid? roomId, string? area, MaintenanceCategory category, TaskPriority priority,
        string description, Guid? reportedBy, DateTime atUtc)
    {
        var a = Text.Clean(area);
        if ((roomId is null) == (a is null)) throw new DomainException("A ticket is for a room or for an area, not both and not neither.");
        if (a?.Length > MaxAreaLength) throw new DomainException($"The area can be at most {MaxAreaLength} characters.");
        PropertyId = propertyId;
        Number = number;
        RoomId = roomId;
        Area = a;
        ReportedBy = reportedBy;
        ReportedAtUtc = atUtc;
        Update(category, priority, description);
    }

    public Guid PropertyId { get; private set; }
    public string Number { get; private set; } = default!;
    public Guid? RoomId { get; private set; }
    public string? Area { get; private set; }
    public MaintenanceCategory Category { get; private set; }
    public TaskPriority Priority { get; private set; }
    public string Description { get; private set; } = default!;
    public Guid? ReportedBy { get; private set; }
    public DateTime ReportedAtUtc { get; private set; }
    public Guid? AssignedToUserId { get; private set; }
    public string? AssignedToName { get; private set; }
    public MaintenanceStatus Status { get; private set; }
    public string? Resolution { get; private set; }
    public DateTime? ResolvedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    /// <summary>The out-of-order / out-of-service period this ticket created, while it blocks the room.</summary>
    public Guid? RoomStatusPeriodId { get; private set; }
    public RoomOperationalStatus? BlockStatus { get; private set; }

    public bool IsOpen => Status is MaintenanceStatus.Open or MaintenanceStatus.InProgress or MaintenanceStatus.OnHold;

    public void Update(MaintenanceCategory category, TaskPriority priority, string description)
    {
        if (Status is MaintenanceStatus.Closed or MaintenanceStatus.Cancelled) throw new DomainException($"A {Status} ticket cannot be changed.", "ticket_closed");
        if (!Enum.IsDefined(category) || !Enum.IsDefined(priority)) throw new DomainException("Unknown category or priority.");
        var d = Text.Clean(description) ?? throw new DomainException("A description is required.");
        if (d.Length > MaxDescriptionLength) throw new DomainException($"The description can be at most {MaxDescriptionLength} characters.");
        Category = category;
        Priority = priority;
        Description = d;
    }

    public void Assign(Guid? userId, string? name)
    {
        if (!IsOpen) throw new DomainException($"A {Status} ticket cannot be reassigned.", "ticket_closed");
        AssignedToUserId = userId;
        AssignedToName = Text.Clean(name);
    }

    /// <summary>Open → InProgress ⇄ OnHold. Resolve, close and cancel have their own methods.</summary>
    public void SetStatus(MaintenanceStatus status)
    {
        var ok = (Status, status) switch
        {
            (MaintenanceStatus.Open, MaintenanceStatus.InProgress) => true,
            (MaintenanceStatus.InProgress, MaintenanceStatus.OnHold) => true,
            (MaintenanceStatus.OnHold, MaintenanceStatus.InProgress) => true,
            (MaintenanceStatus.Open, MaintenanceStatus.OnHold) => true,
            (MaintenanceStatus.Resolved, MaintenanceStatus.InProgress) => true, // reopened: the fix did not hold
            _ => false,
        };
        if (!ok) throw new DomainException($"A ticket cannot go from {Status} to {status}.", "invalid_ticket_transition");
        if (status == MaintenanceStatus.InProgress) ResolvedAtUtc = null;
        Status = status;
    }

    public void Resolve(string resolution, DateTime nowUtc)
    {
        if (Status is not (MaintenanceStatus.Open or MaintenanceStatus.InProgress or MaintenanceStatus.OnHold))
            throw new DomainException($"A {Status} ticket cannot be resolved.", "invalid_ticket_transition");
        Resolution = Text.Clean(resolution) ?? throw new DomainException("A resolution is required.");
        if (Resolution.Length > MaxDescriptionLength) throw new DomainException($"The resolution can be at most {MaxDescriptionLength} characters.");
        Status = MaintenanceStatus.Resolved;
        ResolvedAtUtc = nowUtc;
    }

    public void Close(DateTime nowUtc)
    {
        if (Status != MaintenanceStatus.Resolved) throw new DomainException("Only a resolved ticket can be closed.", "invalid_ticket_transition");
        Status = MaintenanceStatus.Closed;
        ClosedAtUtc = nowUtc;
    }

    public void Cancel(DateTime nowUtc)
    {
        if (Status is not (MaintenanceStatus.Open or MaintenanceStatus.InProgress or MaintenanceStatus.OnHold))
            throw new DomainException($"A {Status} ticket cannot be cancelled.", "invalid_ticket_transition");
        Status = MaintenanceStatus.Cancelled;
        ClosedAtUtc = nowUtc;
    }

    public void Block(Guid periodId, RoomOperationalStatus status)
    {
        if (RoomId is null) throw new DomainException("Only a room ticket can block a room.");
        if (!IsOpen) throw new DomainException("Only an open ticket can block its room.", "ticket_closed");
        if (status == RoomOperationalStatus.InService) throw new DomainException("A block is out of order or out of service.");
        if (RoomStatusPeriodId is not null) throw new DomainException("The ticket already blocks its room.", "already_blocked");
        RoomStatusPeriodId = periodId;
        BlockStatus = status;
    }

    public void Unblock()
    {
        RoomStatusPeriodId = null;
        BlockStatus = null;
    }
}

public class MaintenanceTicketPhoto : BaseEntity, IPropertyScoped
{
    private MaintenanceTicketPhoto() { }

    public MaintenanceTicketPhoto(Guid propertyId, Guid ticketId, string blobName, string contentType, string fileName, int sizeBytes)
    {
        PropertyId = propertyId;
        TicketId = ticketId;
        BlobName = blobName;
        ContentType = contentType;
        FileName = fileName.Length > 200 ? fileName[..200] : fileName;
        SizeBytes = sizeBytes;
    }

    public Guid PropertyId { get; private set; }
    public Guid TicketId { get; private set; }
    public string BlobName { get; private set; } = default!;
    public string ContentType { get; private set; } = default!;
    public string FileName { get; private set; } = default!;
    public int SizeBytes { get; private set; }
}

/// <summary>The ticket's timeline: created, assigned, status changes, blocks. Insert-only.</summary>
public class MaintenanceTicketEvent : BaseEntity, IPropertyScoped
{
    private MaintenanceTicketEvent() { }

    public MaintenanceTicketEvent(Guid propertyId, Guid ticketId, string kind, string? text, Guid? userId, DateTime atUtc)
    {
        PropertyId = propertyId;
        TicketId = ticketId;
        Kind = kind;
        Text = Common.Text.Clean(text) is { Length: > 2000 } t ? t[..2000] : Common.Text.Clean(text);
        UserId = userId;
        AtUtc = atUtc;
    }

    public Guid PropertyId { get; private set; }
    public Guid TicketId { get; private set; }
    public string Kind { get; private set; } = default!;
    public string? Text { get; private set; }
    public Guid? UserId { get; private set; }
    public DateTime AtUtc { get; private set; }
}

// ---------- Mid-stay changes (doc 3(c)) ----------

public enum StayChangeKind { Move = 0, Extend = 1, RateSplit = 2, EarlyCheckIn = 3, LateCheckOut = 4, Shorten = 5 }

/// <summary>One mid-stay change of a reservation, with its reason (approved default 14). Insert-only.</summary>
public class StayChange : BaseEntity, IPropertyScoped
{
    private StayChange() { }

    public StayChange(Guid propertyId, Guid reservationId, Guid? lineId, StayChangeKind kind, DateOnly businessDate, string reason, Guid? userId,
        DateTime atUtc)
    {
        PropertyId = propertyId;
        ReservationId = reservationId;
        LineId = lineId;
        Kind = kind;
        BusinessDate = businessDate;
        Reason = Text.Clean(reason) ?? throw new DomainException("A reason is required.");
        if (Reason.Length > 500) throw new DomainException("The reason can be at most 500 characters.");
        UserId = userId;
        AtUtc = atUtc;
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public Guid? LineId { get; private set; }
    public StayChangeKind Kind { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public Guid? FromRoomId { get; private set; }
    public Guid? ToRoomId { get; private set; }
    public Guid? FromRoomTypeId { get; private set; }
    public Guid? ToRoomTypeId { get; private set; }
    public DateOnly? FromDate { get; private set; }
    public DateOnly? ToDate { get; private set; }
    public decimal? Amount { get; private set; }
    public string Reason { get; private set; } = default!;
    public string DetailsJson { get; private set; } = "{}";
    public Guid? UserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    public StayChange Rooms(Guid? fromRoom, Guid? toRoom, Guid? fromType, Guid? toType)
    {
        FromRoomId = fromRoom;
        ToRoomId = toRoom;
        FromRoomTypeId = fromType;
        ToRoomTypeId = toType;
        return this;
    }

    public StayChange Dates(DateOnly? from, DateOnly? to)
    {
        FromDate = from;
        ToDate = to;
        return this;
    }

    public StayChange With(decimal? amount, string detailsJson)
    {
        Amount = amount is null ? null : Math.Round(amount.Value, 2, MidpointRounding.AwayFromZero);
        DetailsJson = detailsJson;
        return this;
    }
}

// ---------- Pure rules (unit tested) ----------

public enum Occupancy { Vacant = 0, Occupied = 1 }

public static class RoomStatusCode
{
    /// <summary>OOO / OOS when not in service, otherwise V|O + C|D|I (approved plan, section 2).</summary>
    public static string Of(Occupancy occupancy, HousekeepingState housekeeping, RoomOperationalStatus operational) => operational switch
    {
        RoomOperationalStatus.OutOfOrder => "OOO",
        RoomOperationalStatus.OutOfService => "OOS",
        _ => Underlying(occupancy, housekeeping),
    };

    public static string Underlying(Occupancy occupancy, HousekeepingState housekeeping) =>
        (occupancy == Occupancy.Occupied ? "O" : "V") + housekeeping switch
        {
            HousekeepingState.Dirty => "D",
            HousekeepingState.Inspected => "I",
            _ => "C",
        };

    /// <summary>Ready for an arrival: vacant, not out of order, clean (or inspected only, when the property requires inspection).</summary>
    public static bool IsReady(Occupancy occupancy, HousekeepingState housekeeping, RoomOperationalStatus operational, bool inspectionRequired) =>
        occupancy == Occupancy.Vacant && operational != RoomOperationalStatus.OutOfOrder &&
        (housekeeping == HousekeepingState.Inspected || (!inspectionRequired && housekeeping == HousekeepingState.Clean));
}

public static class HousekeepingRules
{
    public static int Minutes(HousekeepingTaskType type) => type switch
    {
        HousekeepingTaskType.Departure => 30,
        HousekeepingTaskType.StayOver => 15,
        HousekeepingTaskType.Turndown => 10,
        HousekeepingTaskType.DeepClean => 90,
        _ => 20,
    };

    /// <summary>Approved default 5.</summary>
    public static TaskPriority Priority(HousekeepingTaskType type, bool arrivalToday, bool vipArrival, DateTime? arrivalEtaUtc, DateTime nowUtc) =>
        type switch
        {
            HousekeepingTaskType.Turndown or HousekeepingTaskType.DeepClean => TaskPriority.Low,
            _ when vipArrival && arrivalToday => TaskPriority.Urgent,
            _ when arrivalToday && arrivalEtaUtc is { } eta && eta - nowUtc <= TimeSpan.FromMinutes(60) => TaskPriority.Urgent,
            _ when arrivalToday => TaskPriority.High,
            HousekeepingTaskType.Reclean => TaskPriority.High,
            _ => TaskPriority.Normal,
        };

    /// <summary>Morning generation has run for the business date once the property's local time passes the task time on that date.</summary>
    public static bool IsGenerationDue(DateOnly businessDate, TimeOnly taskTime, DateTime localNow) =>
        DateOnly.FromDateTime(localNow) > businessDate || (DateOnly.FromDateTime(localNow) == businessDate && TimeOnly.FromDateTime(localNow) >= taskTime);

    /// <summary>A vacant room is due a deep clean when it never had one or the last was at least <paramref name="everyDays"/> days ago (0 = off).</summary>
    public static bool DeepCleanDue(int everyDays, DateOnly? lastDeepClean, DateOnly businessDate) =>
        everyDays > 0 && (lastDeepClean is null || businessDate.DayNumber - lastDeepClean.Value.DayNumber >= everyDays);
}

public sealed record FeeSuggestion(decimal Amount, decimal Percent, string Reason);

public static class StayFeeRules
{
    /// <summary>
    /// Late check-out (approved default 9): free until check-out time + grace on the departure date; then <paramref name="halfPercent"/> % of the last
    /// night's room price until <paramref name="fullNightAfter"/>, and 100 % after it. Checking out after the departure date is a full night.
    /// </summary>
    public static FeeSuggestion? LateCheckOut(DateOnly departure, DateTime localNow, TimeOnly checkOutTime, int graceMinutes, TimeOnly fullNightAfter,
        decimal halfPercent, decimal lastNightPrice)
    {
        var today = DateOnly.FromDateTime(localNow);
        if (today < departure) return null;
        if (today > departure) return Fee(lastNightPrice, 100m, "Checked out after the departure date");
        var time = TimeOnly.FromDateTime(localNow);
        var free = checkOutTime.AddMinutes(graceMinutes, out var wrapped);
        if (wrapped == 0 && time <= free) return null;
        return time >= fullNightAfter
            ? Fee(lastNightPrice, 100m, $"Checked out after {fullNightAfter:HH\\:mm}")
            : Fee(lastNightPrice, halfPercent, $"Checked out after {checkOutTime:HH\\:mm}");
    }

    /// <summary>
    /// Early check-in (approved default 10): free from check-in time − grace; before that <paramref name="halfPercent"/> % of the first night, and 100 %
    /// before <paramref name="fullNightBefore"/> (the guest is really using the night before). Only on the arrival date.
    /// </summary>
    public static FeeSuggestion? EarlyCheckIn(DateOnly arrival, DateTime localNow, TimeOnly checkInTime, int graceMinutes, TimeOnly fullNightBefore,
        decimal halfPercent, decimal firstNightPrice)
    {
        if (DateOnly.FromDateTime(localNow) != arrival) return null;
        var time = TimeOnly.FromDateTime(localNow);
        var free = checkInTime.AddMinutes(-graceMinutes, out var wrapped);
        if (wrapped != 0 || time >= free) return null;
        return time < fullNightBefore
            ? Fee(firstNightPrice, 100m, $"Checked in before {fullNightBefore:HH\\:mm}")
            : Fee(firstNightPrice, halfPercent, $"Checked in before {free:HH\\:mm}");
    }

    private static FeeSuggestion Fee(decimal price, decimal percent, string reason) =>
        new(Math.Round(price * percent / 100m, 2, MidpointRounding.AwayFromZero), percent, reason);
}

public static class StayChangeRules
{
    public const int MaxExtensionNights = 60;

    public static void CheckExtension(DateOnly currentDeparture, DateOnly newDeparture)
    {
        if (newDeparture <= currentDeparture)
            throw new DomainException($"The new departure must be after the current departure ({currentDeparture:yyyy-MM-dd}).", "invalid_extension");
        if (newDeparture.DayNumber - currentDeparture.DayNumber > MaxExtensionNights)
            throw new DomainException($"A stay can be extended by at most {MaxExtensionNights} nights at a time.", "invalid_extension");
    }

    /// <summary>A rate range must lie inside the stay and, in house, start on or after the business date.</summary>
    public static void CheckRateRange(DateOnly arrival, DateOnly departure, DateOnly from, DateOnly to, bool inHouse, DateOnly businessDate)
    {
        if (to <= from) throw new DomainException("The range must cover at least one night.", "invalid_range");
        if (from < arrival || to > departure) throw new DomainException("The range must lie inside the stay.", "invalid_range");
        if (inHouse && from < businessDate)
            throw new DomainException($"Nights before the business date ({businessDate:yyyy-MM-dd}) cannot be repriced.", "night_posted");
    }
}
