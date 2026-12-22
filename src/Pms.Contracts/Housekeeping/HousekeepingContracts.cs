using System.Text.Json.Serialization;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Rooms;

namespace Pms.Contracts.Housekeeping;

[JsonConverter(typeof(JsonStringEnumConverter<Occupancy>))]
public enum Occupancy { Vacant, Occupied }

[JsonConverter(typeof(JsonStringEnumConverter<HousekeepingTaskType>))]
public enum HousekeepingTaskType { Departure, StayOver, Turndown, DeepClean, Reclean }

[JsonConverter(typeof(JsonStringEnumConverter<TaskPriority>))]
public enum TaskPriority { Low, Normal, High, Urgent }

[JsonConverter(typeof(JsonStringEnumConverter<HousekeepingTaskStatus>))]
public enum HousekeepingTaskStatus { Pending, InProgress, Done, Inspected, Failed, DoNotDisturb, Skipped, Cancelled }

[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceCategory>))]
public enum MaintenanceCategory { Plumbing, Electrical, AirConditioning, Furniture, Appliance, Safety, Cleaning, Other }

[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceStatus>))]
public enum MaintenanceStatus { Open, InProgress, OnHold, Resolved, Closed, Cancelled }

[JsonConverter(typeof(JsonStringEnumConverter<StayChangeKind>))]
public enum StayChangeKind { Move, Extend, RateSplit, EarlyCheckIn, LateCheckOut, Shorten }

/// <summary>SignalR hub path and message names (Pms.Api hosts the hub; Pms.Web's JS connects to it).</summary>
public static class RealtimeHub
{
    public const string Path = "/hubs/rooms";
    public const string Join = "Join";
    public const string RoomStatus = "roomStatus";
    public const string TasksChanged = "tasksChanged";
    public const string TicketsChanged = "ticketsChanged";
    /// <summary>A booking, its room, a block or its money changed: Stay View reloads.</summary>
    public const string StaysChanged = "staysChanged";
}

// ---------- Room status board ----------

/// <param name="Code">VC, VD, VI, OC, OD, OI, OOO or OOS.</param>
/// <param name="Underlying">Occupancy + housekeeping (VC … OI), also for rooms not in service.</param>
public sealed record RoomStatusDto(Guid RoomId, string RoomNumber, int Floor, Guid RoomTypeId, string RoomTypeCode, Occupancy Occupancy,
    HousekeepingState Housekeeping, RoomOperationalStatus Operational, string Code, string Underlying, bool Ready, bool DueOut, bool Arriving,
    bool DoNotDisturb, bool OpenTicket, string? GuestName, string? OperationalReason, DateTime? HousekeepingChangedAtUtc);

public sealed record RoomBoardResponse(DateOnly BusinessDate, bool InspectionRequired, IReadOnlyList<RoomStatusDto> Rooms,
    IReadOnlyDictionary<string, int> Counts);

public sealed class RoomBoardQuery
{
    public int? Floor { get; set; }
    public Guid? RoomTypeId { get; set; }
    public Occupancy? Occupancy { get; set; }
    public HousekeepingState? Housekeeping { get; set; }
    public RoomOperationalStatus? Operational { get; set; }
    /// <summary>dueout, arriving, dnd, ticket, ready.</summary>
    public string? Flag { get; set; }
}

public sealed record RoomStatusEventDto(Guid Id, string Dimension, string? From, string To, string Cause, string? User, DateTime AtUtc, DateOnly BusinessDate);

public sealed record RoomStatusRealtimeMessage(Guid PropertyId, IReadOnlyList<RoomStatusDto> Rooms);

// ---------- Tasks ----------

public sealed record HousekeepingTaskDto(Guid Id, Guid RoomId, string RoomNumber, int Floor, string RoomTypeCode, DateOnly BusinessDate,
    HousekeepingTaskType Type, TaskPriority Priority, HousekeepingTaskStatus Status, Guid? AssignedToUserId, string? AssignedTo, int SortOrder,
    int Minutes, string RoomCode, bool GuestInRoom, bool ArrivalToday, TimeOnly? ArrivalEta, bool VipArrival, DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc, string? Notes, Guid? ReservationId);

public sealed class TaskListQuery : ListQuery
{
    public DateOnly? Date { get; set; }
    public Guid? AttendantId { get; set; }
    public bool? Unassigned { get; set; }
    public HousekeepingTaskStatus? Status { get; set; }
    public HousekeepingTaskType? Type { get; set; }
}

public sealed record AttendantColumn(Guid? UserId, string Name, int Count, int Minutes, IReadOnlyList<HousekeepingTaskDto> Tasks);

public sealed record TaskBoardResponse(DateOnly Date, DateOnly BusinessDate, IReadOnlyList<AttendantColumn> Columns, int Open, int Done);

public sealed record AttendantDto(Guid UserId, string Name, string UserName);

public sealed record GenerateTasksResponse(DateOnly Date, int Created, int Converted, int RoomsDirtied);

public sealed record CreateTaskRequest(Guid RoomId, HousekeepingTaskType Type, TaskPriority? Priority, Guid? AttendantId, string? Notes);

/// <param name="AttendantId">Null: unassigned.</param>
/// <param name="SortOrder">Position in the attendant's list (0-based); later tasks move down.</param>
public sealed record AssignTaskRequest(Guid? AttendantId, int SortOrder);

public sealed record SetTaskPriorityRequest(TaskPriority Priority);

public sealed record TaskNoteRequest(string? Notes);

public sealed record TaskReasonRequest(string Reason);

// ---------- Inspections ----------

public sealed record InspectionQueueItem(Guid RoomId, string RoomNumber, int Floor, string RoomTypeCode, Guid? TaskId, HousekeepingTaskType? TaskType,
    string? CleanedBy, Guid? CleanedById, DateTime? FinishedAtUtc, bool ArrivalToday, bool VipArrival, string RoomCode);

public sealed record InspectRequest(Guid RoomId, Guid? TaskId, bool Passed, string? Notes);

public sealed record InspectResponse(Guid InspectionId, HousekeepingState Housekeeping, Guid? RecleanTaskId);

// ---------- Maintenance ----------

public sealed record MaintenanceTicketRow(Guid Id, string Number, Guid? RoomId, string? RoomNumber, string? Area, MaintenanceCategory Category,
    TaskPriority Priority, MaintenanceStatus Status, string Description, string? AssignedTo, DateTime ReportedAtUtc, string? ReportedBy,
    RoomOperationalStatus? BlockStatus, int Photos);

public sealed record MaintenancePhotoDto(Guid Id, string FileName, string ContentType, int SizeBytes, DateTime UploadedAtUtc);

public sealed record MaintenanceEventDto(string Kind, string? Text, string? User, DateTime AtUtc);

public sealed record MaintenanceTicketDetail(Guid Id, string Number, Guid? RoomId, string? RoomNumber, string? Area, MaintenanceCategory Category,
    TaskPriority Priority, MaintenanceStatus Status, string Description, Guid? AssignedToUserId, string? AssignedTo, string? Resolution,
    DateTime ReportedAtUtc, string? ReportedBy, DateTime? ResolvedAtUtc, DateTime? ClosedAtUtc, RoomOperationalStatus? BlockStatus,
    Guid? RoomStatusPeriodId, DateOnly? BlockedUntil, IReadOnlyList<MaintenancePhotoDto> Photos, IReadOnlyList<MaintenanceEventDto> Events,
    string Version);

public sealed class MaintenanceListQuery : ListQuery
{
    public MaintenanceStatus? Status { get; set; }
    /// <summary>Open, in progress and on hold.</summary>
    public bool? OpenOnly { get; set; }
    public TaskPriority? Priority { get; set; }
    public MaintenanceCategory? Category { get; set; }
    public Guid? RoomId { get; set; }
    public Guid? AssignedToUserId { get; set; }
}

/// <param name="Block">Take the room out of order or out of service until <paramref name="BlockedUntil"/> while the ticket is open.</param>
public sealed record CreateMaintenanceRequest(Guid? RoomId, string? Area, MaintenanceCategory Category, TaskPriority Priority, string Description,
    RoomOperationalStatus? Block = null, DateOnly? BlockedUntil = null);

public sealed record UpdateMaintenanceRequest(MaintenanceCategory Category, TaskPriority Priority, string Description);

public sealed record AssignMaintenanceRequest(Guid? UserId, string? Name);

public sealed record MaintenanceStatusRequest(MaintenanceStatus Status, string? Note);

public sealed record ResolveMaintenanceRequest(string Resolution);

public sealed record BlockRoomRequest(RoomOperationalStatus Status, DateOnly Until);

public sealed record MaintenanceCreatedResponse(Guid Id, string Number);

// ---------- Settings ----------

public sealed record HousekeepingSettings(TimeOnly HousekeepingTaskTime, bool TurndownEnabled, TimeOnly TurndownTime, int DeepCleanEveryDays,
    bool InspectionRequired, int LateCheckOutGraceMinutes, TimeOnly LateCheckOutFullNightAfter, decimal LateCheckOutHalfPercent,
    bool EarlyCheckInFeeEnabled, int EarlyCheckInGraceMinutes, TimeOnly EarlyCheckInFullNightBefore, decimal EarlyCheckInHalfPercent,
    TimeOnly CheckInTime, TimeOnly CheckOutTime, string TimeZoneId, bool LateCheckOutFeeEnabled = true);

public sealed record UpdateHousekeepingSettingsRequest(TimeOnly HousekeepingTaskTime, bool TurndownEnabled, TimeOnly TurndownTime, int DeepCleanEveryDays,
    bool InspectionRequired, int LateCheckOutGraceMinutes, TimeOnly LateCheckOutFullNightAfter, decimal LateCheckOutHalfPercent,
    bool EarlyCheckInFeeEnabled, int EarlyCheckInGraceMinutes, TimeOnly EarlyCheckInFullNightBefore, decimal EarlyCheckInHalfPercent,
    bool LateCheckOutFeeEnabled = true);

// ---------- Mid-stay changes ----------

public sealed record FeeSuggestionDto(decimal Amount, decimal Percent, string Reason, string CurrencyCode);

[JsonConverter(typeof(JsonStringEnumConverter<MoveRateOption>))]
public enum MoveRateOption { Keep, Reprice }

public sealed record MoveRoomRequest(Guid RoomId, string Reason, MoveRateOption Rate = MoveRateOption.Keep, Guid? RatePlanId = null, bool Force = false);

public sealed record MoveRoomResponse(Guid ReservationId, Guid FromRoomId, string FromRoomNumber, Guid ToRoomId, string ToRoomNumber, bool TypeChanged,
    int NightsRepriced, decimal NewTotal);

public sealed record ExtensionNightDto(DateOnly Date, int LineNumber, string RoomTypeCode, string RatePlanCode, decimal Total);

/// <param name="DepositTopUp">What the deposit policy asks for on top of deposits and payments so far; 0 when nothing.</param>
public sealed record ExtensionQuote(Guid ReservationId, DateOnly CurrentDeparture, DateOnly NewDeparture, int ExtraNights, decimal ExtraTotal,
    decimal NewTotal, decimal DepositTopUp, string CurrencyCode, bool Available, IReadOnlyList<string> Problems, IReadOnlyList<ExtensionNightDto> Nights);

public sealed record ExtensionPayment(PaymentMethod Method, decimal Amount, string? CardToken = null, string? Reference = null);

/// <param name="Overbook">Extend even when nights are short (needs reservations.overbook; the reason is recorded).</param>
public sealed record ExtendStayRequest(DateOnly NewDeparture, string Reason, Guid? RatePlanId = null, ExtensionPayment? Payment = null, bool Overbook = false);

public sealed record ExtendStayResponse(Guid ReservationId, DateOnly NewDeparture, int ExtraNights, decimal ExtraTotal, decimal NewTotal,
    decimal DepositTopUp, decimal Paid);

public sealed record ChangeNightRatesRequest(DateOnly From, DateOnly To, Guid RatePlanId, string Reason);

public sealed record ChangeNightRatesResponse(Guid ReservationId, int Nights, decimal OldTotal, decimal NewTotal);

/// <param name="Until">Agreed local time on the departure date; null removes the agreement.</param>
/// <param name="Fee">Empty: the suggested fee. Lower than suggested needs <c>folio.adjust</c> and a waiver reason.</param>
public sealed record LateCheckOutRequest(TimeOnly? Until, decimal? Fee = null, string? WaiverReason = null);

public sealed record LateCheckOutResponse(TimeOnly? Until, decimal FeePosted, FeeSuggestionDto? Suggested);

public sealed record StayChangeDto(Guid Id, StayChangeKind Kind, DateOnly BusinessDate, int? LineNumber, string? FromRoom, string? ToRoom,
    string? FromRoomType, string? ToRoomType, DateOnly? FromDate, DateOnly? ToDate, decimal? Amount, string Reason, string? User, DateTime AtUtc);

public sealed record NightRateSegmentDto(int LineNumber, DateOnly From, DateOnly To, Guid RatePlanId, string RatePlanCode, decimal Total);
