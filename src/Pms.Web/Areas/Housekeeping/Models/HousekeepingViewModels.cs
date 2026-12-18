using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Rooms;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Housekeeping.Models;

// View models for the Housekeeping area (Phase 7). Contracts DTOs never reach a view; DataAnnotations are client hints only.

internal static class HkFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Date(DateOnly d) => d.ToString("ddd d MMM yyyy", Inv);
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", Inv);
    public static string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv);
    public static string Utc(DateTime d) => d.ToString("d MMM HH:mm 'UTC'", Inv);
    public static string Time(TimeOnly t) => t.ToString("HH:mm", Inv);

    public static string Housekeeping(HousekeepingState s) => s switch
    {
        HousekeepingState.Clean => "Clean",
        HousekeepingState.Inspected => "Inspected",
        _ => "Dirty",
    };

    public static string Type(HousekeepingTaskType t) => t switch
    {
        HousekeepingTaskType.StayOver => "Stay-over",
        HousekeepingTaskType.DeepClean => "Deep clean",
        _ => t.ToString(),
    };

    public static string Status(HousekeepingTaskStatus s) => s switch
    {
        HousekeepingTaskStatus.InProgress => "In progress",
        HousekeepingTaskStatus.DoNotDisturb => "Do not disturb",
        _ => s.ToString(),
    };

    public static string Status(MaintenanceStatus s) => s switch
    {
        MaintenanceStatus.InProgress => "In progress",
        MaintenanceStatus.OnHold => "On hold",
        _ => s.ToString(),
    };

    public static string Category(MaintenanceCategory c) => c switch
    {
        MaintenanceCategory.AirConditioning => "Air conditioning",
        _ => c.ToString(),
    };

    public static string Block(RoomOperationalStatus? s) => s switch
    {
        RoomOperationalStatus.OutOfOrder => "Out of order",
        RoomOperationalStatus.OutOfService => "Out of service",
        _ => "",
    };

    public static string Service(RoomOperationalStatus s) => s == RoomOperationalStatus.InService ? "In service" : Block(s);

    /// <summary>Bootstrap colour per room status code (board legend).</summary>
    public static string CodeClass(string code) => code switch
    {
        "VC" => "text-bg-success",
        "VI" => "text-bg-primary",
        "VD" => "text-bg-danger",
        "OC" => "text-bg-info",
        "OI" => "text-bg-info",
        "OD" => "text-bg-warning",
        "OOO" => "text-bg-dark",
        "OOS" => "text-bg-secondary",
        _ => "text-bg-light",
    };

    public static string CodeLabel(string code) => code switch
    {
        "VC" => "Vacant clean",
        "VI" => "Vacant inspected",
        "VD" => "Vacant dirty",
        "OC" => "Occupied clean",
        "OI" => "Occupied inspected",
        "OD" => "Occupied dirty",
        "OOO" => "Out of order",
        "OOS" => "Out of service",
        _ => code,
    };

    public static string PriorityClass(TaskPriority p) => p switch
    {
        TaskPriority.Urgent => "text-bg-danger",
        TaskPriority.High => "text-bg-warning",
        TaskPriority.Low => "text-bg-light",
        _ => "text-bg-secondary",
    };

    public static IEnumerable<SelectListItem> Options<TEnum>(Func<TEnum, string> label, TEnum? selected = null) where TEnum : struct, Enum =>
        Enum.GetValues<TEnum>().Select(v => new SelectListItem(label(v), v.ToString(), selected is { } s && s.Equals(v)));
}

/// <summary>What the signed-in user may do here (the API checks again).</summary>
public sealed record HkRights(bool Update, bool Assign, bool Inspect, bool MaintenanceRead, bool MaintenanceCreate, bool MaintenanceManage,
    bool OutOfOrder, bool Settings, bool SetState);

// ---------- Room status board ----------

public sealed record RoomCellViewModel(Guid Id, string Number, string Type, string Code, string CodeClass, string Label, bool Ready, bool DueOut,
    bool Arriving, bool Dnd, bool Ticket, string? Guest, string? Reason, HousekeepingState State)
{
    public static RoomCellViewModel From(RoomStatusDto r) => new(r.RoomId, r.RoomNumber, r.RoomTypeCode, r.Code, HkFormat.CodeClass(r.Code),
        $"{HkFormat.CodeLabel(r.Code)} ({HkFormat.CodeLabel(r.Underlying)})", r.Ready, r.DueOut, r.Arriving, r.DoNotDisturb, r.OpenTicket, r.GuestName,
        r.OperationalReason, r.Housekeeping);
}

public sealed class BoardViewModel
{
    public required string BusinessDate { get; init; }
    public bool InspectionRequired { get; init; }
    public required IReadOnlyList<(string Code, string Label, string Class, int Count)> Legend { get; init; }
    public required IReadOnlyList<(int Floor, IReadOnlyList<RoomCellViewModel> Rooms)> Floors { get; init; }
    public required RoomBoardQuery Filter { get; init; }
    public required IReadOnlyList<SelectListItem> FloorOptions { get; init; }
    public required HkRights Rights { get; init; }

    public static readonly string[] Codes = ["VC", "VI", "VD", "OC", "OI", "OD", "OOO", "OOS"];

    public static BoardViewModel From(RoomBoardResponse r, RoomBoardQuery filter, IReadOnlyList<int> floors, HkRights rights) => new()
    {
        BusinessDate = HkFormat.Date(r.BusinessDate),
        InspectionRequired = r.InspectionRequired,
        Legend = Codes.Select(c => (c, HkFormat.CodeLabel(c), HkFormat.CodeClass(c), r.Counts.GetValueOrDefault(c))).ToList(),
        Floors = r.Rooms.GroupBy(x => x.Floor).OrderBy(g => g.Key)
            .Select(g => (g.Key, (IReadOnlyList<RoomCellViewModel>)g.Select(RoomCellViewModel.From).ToList())).ToList(),
        Filter = filter,
        FloorOptions = floors.Select(f => new SelectListItem($"Floor {f}", f.ToString(CultureInfo.InvariantCulture), filter.Floor == f)).ToList(),
        Rights = rights,
    };
}

public sealed record HistoryRowViewModel(string Dimension, string Change, string Cause, string? User, string AtIso, string AtText);

public sealed record HistoryViewModel(string RoomNumber, IReadOnlyList<HistoryRowViewModel> Rows, int Total);

// ---------- Tasks ----------

public sealed record TaskCardViewModel(Guid Id, string Room, int Floor, string Type, string TypeLabel, TaskPriority Priority, string PriorityClass,
    HousekeepingTaskStatus Status, string StatusLabel, bool Open, int Minutes, string RoomCode, string RoomCodeClass, bool GuestInRoom, bool Arrival,
    string? Eta, bool Vip, string? Notes, string? AssignedTo, string? StartedIso, string? FinishedIso)
{
    public static TaskCardViewModel From(HousekeepingTaskDto t) => new(t.Id, t.RoomNumber, t.Floor, t.RoomTypeCode, HkFormat.Type(t.Type), t.Priority,
        HkFormat.PriorityClass(t.Priority), t.Status, HkFormat.Status(t.Status),
        t.Status is HousekeepingTaskStatus.Pending or HousekeepingTaskStatus.InProgress or HousekeepingTaskStatus.DoNotDisturb, t.Minutes, t.RoomCode,
        HkFormat.CodeClass(t.RoomCode), t.GuestInRoom, t.ArrivalToday, t.ArrivalEta is { } e ? HkFormat.Time(e) : null, t.VipArrival, t.Notes, t.AssignedTo,
        t.StartedAtUtc is { } s ? HkFormat.Iso(s) : null, t.FinishedAtUtc is { } f ? HkFormat.Iso(f) : null);
}

public sealed record TaskColumnViewModel(Guid? AttendantId, string Name, int Count, int Minutes, IReadOnlyList<TaskCardViewModel> Tasks);

public sealed class TaskBoardViewModel
{
    public required string Date { get; init; }
    public required string DateIso { get; init; }
    public bool IsToday { get; init; }
    public int Open { get; init; }
    public int Done { get; init; }
    public required IReadOnlyList<TaskColumnViewModel> Columns { get; init; }
    public required HkRights Rights { get; init; }

    public static TaskBoardViewModel From(TaskBoardResponse r, HkRights rights) => new()
    {
        Date = HkFormat.Date(r.Date), DateIso = HkFormat.Iso(r.Date), IsToday = r.Date == r.BusinessDate, Open = r.Open, Done = r.Done, Rights = rights,
        Columns = r.Columns.Select(c => new TaskColumnViewModel(c.UserId, c.Name, c.Count, c.Minutes, c.Tasks.Select(TaskCardViewModel.From).ToList())).ToList(),
    };
}

public sealed class TaskFormViewModel
{
    [Required, Display(Name = "Room")] public Guid? RoomId { get; set; }
    [Display(Name = "Type")] public HousekeepingTaskType Type { get; set; } = HousekeepingTaskType.Departure;
    [Display(Name = "Priority")] public TaskPriority? Priority { get; set; }
    [Display(Name = "Attendant")] public Guid? AttendantId { get; set; }
    [StringLength(1000), Display(Name = "Notes")] public string? Notes { get; set; }

    public IReadOnlyList<SelectListItem> Rooms { get; set; } = [];
    public IReadOnlyList<SelectListItem> Attendants { get; set; } = [];

    public CreateTaskRequest ToRequest() => new(RoomId!.Value, Type, Priority, AttendantId, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
}

public sealed record MyTasksViewModel(string Name, IReadOnlyList<TaskCardViewModel> Tasks, int Open, int Minutes);

// ---------- Inspections ----------

public sealed record InspectionRowViewModel(Guid RoomId, string Room, int Floor, string Type, Guid? TaskId, string? TaskType, string? CleanedBy,
    string? FinishedIso, bool Arrival, bool Vip, string Code, string CodeClass);

public sealed record InspectionQueueViewModel(IReadOnlyList<InspectionRowViewModel> Rows);

public sealed class FailInspectionViewModel
{
    public Guid RoomId { get; set; }
    public Guid? TaskId { get; set; }
    public string Room { get; set; } = "";
    [Required(ErrorMessage = "Say what was not right."), StringLength(1000), Display(Name = "What needs redoing")] public string Notes { get; set; } = "";
}

// ---------- Maintenance ----------

public sealed record TicketRowViewModel(Guid Id, string Number, string Where, string Category, TaskPriority Priority, string PriorityClass, string Status,
    bool Open, string Description, string? AssignedTo, string ReportedIso, string ReportedText, string? Block, int Photos)
{
    public static TicketRowViewModel From(MaintenanceTicketRow t) => new(t.Id, t.Number, t.RoomNumber is { } r ? $"Room {r}" : t.Area ?? "",
        HkFormat.Category(t.Category), t.Priority, HkFormat.PriorityClass(t.Priority), HkFormat.Status(t.Status),
        t.Status is MaintenanceStatus.Open or MaintenanceStatus.InProgress or MaintenanceStatus.OnHold,
        t.Description.Length > 90 ? t.Description[..90] + "…" : t.Description, t.AssignedTo, HkFormat.Iso(t.ReportedAtUtc), HkFormat.Utc(t.ReportedAtUtc),
        t.BlockStatus is null ? null : HkFormat.Block(t.BlockStatus), t.Photos);
}

public sealed class TicketListViewModel
{
    public required PagedViewModel<TicketRowViewModel> List { get; init; }
    public MaintenanceStatus? Status { get; init; }
    public bool? OpenOnly { get; init; }
    public TaskPriority? Priority { get; init; }
    public MaintenanceCategory? Category { get; init; }
    public required HkRights Rights { get; init; }
}

public sealed class TicketFormViewModel
{
    [Display(Name = "Room")] public Guid? RoomId { get; set; }
    /// <summary>The public area. Not called Area: MVC would bind the route's area name into it.</summary>
    [StringLength(100), Display(Name = "Or area")] public string? Location { get; set; }
    [Display(Name = "Category")] public MaintenanceCategory Category { get; set; } = MaintenanceCategory.Other;
    [Display(Name = "Priority")] public TaskPriority Priority { get; set; } = TaskPriority.Normal;
    [Required, StringLength(2000), Display(Name = "What is wrong")] public string Description { get; set; } = "";
    [Display(Name = "Take the room out")] public RoomOperationalStatus? Block { get; set; }
    [Display(Name = "Expected back on")] public DateOnly? BlockedUntil { get; set; }

    public IReadOnlyList<SelectListItem> Rooms { get; set; } = [];
    public bool CanBlock { get; set; }

    public CreateMaintenanceRequest ToRequest() => new(RoomId, RoomId is null ? Location?.Trim() : null, Category, Priority, Description.Trim(),
        RoomId is null ? null : Block, RoomId is null || Block is null ? null : BlockedUntil);
}

public sealed record TicketPhotoViewModel(Guid Id, string FileName, string Size);
public sealed record TicketEventViewModel(string Kind, string? Text, string? User, string AtIso, string AtText);

public sealed class TicketDetailViewModel
{
    public required Guid Id { get; init; }
    public required string Number { get; init; }
    public required string Where { get; init; }
    public Guid? RoomId { get; init; }
    public required string Category { get; init; }
    public MaintenanceCategory CategoryValue { get; init; }
    public TaskPriority Priority { get; init; }
    public required string PriorityClass { get; init; }
    public MaintenanceStatus Status { get; init; }
    public required string StatusLabel { get; init; }
    public bool Open { get; init; }
    public required string Description { get; init; }
    public string? AssignedTo { get; init; }
    public string? Resolution { get; init; }
    public required string ReportedText { get; init; }
    public string? ReportedBy { get; init; }
    public string? Block { get; init; }
    public bool Blocked { get; init; }
    public string? BlockedUntil { get; init; }
    public required IReadOnlyList<TicketPhotoViewModel> Photos { get; init; }
    public required IReadOnlyList<TicketEventViewModel> Events { get; init; }
    public IReadOnlyList<SelectListItem> Assignees { get; init; } = [];
    public required HkRights Rights { get; init; }
    public bool CanAddPhoto => Photos.Count < 6 && Rights.MaintenanceCreate;
    public string DefaultUntil { get; init; } = "";

    public static TicketDetailViewModel From(MaintenanceTicketDetail t, HkRights rights, IReadOnlyList<SelectListItem> assignees, DateOnly today) => new()
    {
        Id = t.Id, Number = t.Number, Where = t.RoomNumber is { } r ? $"Room {r}" : t.Area ?? "", RoomId = t.RoomId, Category = HkFormat.Category(t.Category),
        CategoryValue = t.Category, Priority = t.Priority, PriorityClass = HkFormat.PriorityClass(t.Priority), Status = t.Status,
        StatusLabel = HkFormat.Status(t.Status), Open = t.Status is MaintenanceStatus.Open or MaintenanceStatus.InProgress or MaintenanceStatus.OnHold,
        Description = t.Description, AssignedTo = t.AssignedTo, Resolution = t.Resolution, ReportedText = HkFormat.Utc(t.ReportedAtUtc), ReportedBy = t.ReportedBy,
        Block = t.BlockStatus is null ? null : HkFormat.Block(t.BlockStatus), Blocked = t.BlockStatus is not null,
        BlockedUntil = t.BlockedUntil is { } u ? HkFormat.Date(u) : null,
        Photos = t.Photos.Select(p => new TicketPhotoViewModel(p.Id, p.FileName, $"{p.SizeBytes / 1024.0:0} KB")).ToList(),
        Events = t.Events.Select(e => new TicketEventViewModel(e.Kind, e.Text, e.User, HkFormat.Iso(e.AtUtc), HkFormat.Utc(e.AtUtc))).Reverse().ToList(),
        Assignees = assignees, Rights = rights, DefaultUntil = HkFormat.Iso((t.BlockedUntil ?? today).AddDays(t.BlockedUntil is null ? 1 : 0)),
    };
}

// ---------- Settings ----------

public sealed class HkSettingsViewModel
{
    [Display(Name = "Generate the day's tasks at")] public TimeOnly HousekeepingTaskTime { get; set; } = new(6, 0);
    [Display(Name = "Turndown service")] public bool TurndownEnabled { get; set; }
    [Display(Name = "Turndown time")] public TimeOnly TurndownTime { get; set; } = new(18, 0);
    [Range(0, 365), Display(Name = "Deep clean every (days, 0 = off)")] public int DeepCleanEveryDays { get; set; }
    [Display(Name = "Rooms must be inspected before sale")] public bool InspectionRequired { get; set; }
    [Display(Name = "Charge for late check-out")] public bool LateCheckOutFeeEnabled { get; set; } = true;
    [Range(0, 240), Display(Name = "Late check-out grace (minutes)")] public int LateCheckOutGraceMinutes { get; set; } = 30;
    [Display(Name = "Full night after")] public TimeOnly LateCheckOutFullNightAfter { get; set; } = new(18, 0);
    [Range(0, 100), Display(Name = "Late check-out (% of a night)")] public decimal LateCheckOutHalfPercent { get; set; } = 50;
    [Display(Name = "Charge for early check-in")] public bool EarlyCheckInFeeEnabled { get; set; } = true;
    [Range(0, 240), Display(Name = "Early check-in grace (minutes)")] public int EarlyCheckInGraceMinutes { get; set; } = 60;
    [Display(Name = "Full night before")] public TimeOnly EarlyCheckInFullNightBefore { get; set; } = new(6, 0);
    [Range(0, 100), Display(Name = "Early check-in (% of a night)")] public decimal EarlyCheckInHalfPercent { get; set; } = 50;

    public string CheckInTime { get; set; } = "";
    public string CheckOutTime { get; set; } = "";
    public string TimeZoneId { get; set; } = "";
    public bool CanEdit { get; set; }

    public static HkSettingsViewModel From(HousekeepingSettings s, bool canEdit) => new()
    {
        HousekeepingTaskTime = s.HousekeepingTaskTime, TurndownEnabled = s.TurndownEnabled, TurndownTime = s.TurndownTime, DeepCleanEveryDays = s.DeepCleanEveryDays,
        InspectionRequired = s.InspectionRequired, LateCheckOutGraceMinutes = s.LateCheckOutGraceMinutes, LateCheckOutFullNightAfter = s.LateCheckOutFullNightAfter,
        LateCheckOutHalfPercent = s.LateCheckOutHalfPercent, EarlyCheckInFeeEnabled = s.EarlyCheckInFeeEnabled, EarlyCheckInGraceMinutes = s.EarlyCheckInGraceMinutes,
        EarlyCheckInFullNightBefore = s.EarlyCheckInFullNightBefore, EarlyCheckInHalfPercent = s.EarlyCheckInHalfPercent, CheckInTime = HkFormat.Time(s.CheckInTime),
        CheckOutTime = HkFormat.Time(s.CheckOutTime), TimeZoneId = s.TimeZoneId, CanEdit = canEdit, LateCheckOutFeeEnabled = s.LateCheckOutFeeEnabled,
    };

    public UpdateHousekeepingSettingsRequest ToRequest() => new(HousekeepingTaskTime, TurndownEnabled, TurndownTime, DeepCleanEveryDays, InspectionRequired,
        LateCheckOutGraceMinutes, LateCheckOutFullNightAfter, LateCheckOutHalfPercent, EarlyCheckInFeeEnabled, EarlyCheckInGraceMinutes,
        EarlyCheckInFullNightBefore, EarlyCheckInHalfPercent, LateCheckOutFeeEnabled);
}

// ---------- Room count (Phase 8, doc 6(j)) ----------

public sealed class RoomCountRowViewModel
{
    public Guid RoomId { get; set; }
    public string RoomNumber { get; set; } = "";
    public int Floor { get; set; }
    public string RoomType { get; set; } = "";
    public Pms.Contracts.Reporting.ObservedOccupancy? Observed { get; set; }

    [System.ComponentModel.DataAnnotations.Range(1, 20)]
    public int? Persons { get; set; }

    [System.ComponentModel.DataAnnotations.StringLength(200)]
    public string? Note { get; set; }
}

public sealed class RoomCountViewModel
{
    public DateOnly BusinessDate { get; set; }
    public string? LastSubmitted { get; set; }
    public List<RoomCountRowViewModel> Rooms { get; set; } = [];
    public bool CanSubmit { get; set; }

    public static RoomCountViewModel From(Pms.Contracts.Reporting.RoomCountSheet s, bool canSubmit) => new()
    {
        BusinessDate = s.BusinessDate,
        LastSubmitted = s.LastSubmittedAtUtc is { } at ? $"{HkFormat.Utc(at)}{(s.LastSubmittedBy is null ? "" : " by " + s.LastSubmittedBy)}" : null,
        Rooms = s.Rooms.Select(r => new RoomCountRowViewModel
        {
            RoomId = r.RoomId, RoomNumber = r.RoomNumber, Floor = r.Floor, RoomType = r.RoomType, Observed = r.Observed, Persons = r.Persons, Note = r.Note,
        }).ToList(),
        CanSubmit = canSubmit,
    };
}
