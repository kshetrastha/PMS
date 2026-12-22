using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Rooms;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Models;

// ---------- Room types ----------

public sealed record RoomTypesIndexViewModel(PagedViewModel<RoomTypeRowViewModel> List, bool? IsActive, bool CanManage);

public sealed record RoomTypeRowViewModel(
    Guid Id, string Code, string Name, string Capacity, string BaseRate, string MinimumRate, string? Beds,
    int ActiveRooms, string Amenities, bool IsActive)
{
    public static RoomTypeRowViewModel From(RoomTypeListItem t) => new(
        t.Id, t.Code, t.Name, $"{t.MaxAdults}A + {t.MaxChildren}C · max {t.MaxOccupancy} · base {t.BaseOccupancy}",
        MoneyFormat.Format(t.BaseRate, t.CurrencyCode), MoneyFormat.Format(t.MinimumRate, t.CurrencyCode), t.BedConfiguration,
        t.ActiveRoomCount, string.Join(", ", t.Amenities), t.IsActive);
}

public static class MoneyFormat
{
    public static string Format(decimal amount, string currency) =>
        $"{currency} {amount.ToString("#,##0.00", System.Globalization.CultureInfo.InvariantCulture)}";
}

public sealed class RoomTypeFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    public string? CurrencyCode { get; set; } // display only; blank on a new type, so it must not be implicitly required
    public int ActiveRoomCount { get; set; }

    [Required, StringLength(16), RegularExpression("^[A-Za-z0-9_-]+$", ErrorMessage = "Letters, digits, _ or - only.")]
    public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(2000)] public string? Description { get; set; }

    [Range(1, 20), Display(Name = "Max adults")] public int MaxAdults { get; set; } = 2;
    [Range(0, 20), Display(Name = "Max children")] public int MaxChildren { get; set; }
    [Range(1, 20), Display(Name = "Max occupancy")] public int MaxOccupancy { get; set; } = 2;
    [Range(1, 20), Display(Name = "Base occupancy")] public int BaseOccupancy { get; set; } = 2;

    [Range(0, 99_999_999.99), Display(Name = "Base rate")] public decimal BaseRate { get; set; }
    [Range(0, 99_999_999.99), Display(Name = "Minimum rate (floor)")] public decimal MinimumRate { get; set; }

    [StringLength(128), Display(Name = "Bed configuration")] public string? BedConfiguration { get; set; }
    [Range(0, 99_999), Display(Name = "Size (m²)")] public decimal? SizeSqm { get; set; }
    [Range(0, 9999), Display(Name = "Sort order")] public int SortOrder { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    [Display(Name = "Amenities")] public List<Guid> AmenityIds { get; set; } = [];
    public IReadOnlyList<SelectListItem> AmenityOptions { get; set; } = [];

    public static RoomTypeFormViewModel From(RoomTypeDetail t) => new()
    {
        Id = t.Id, Version = t.Version, CurrencyCode = t.CurrencyCode, ActiveRoomCount = t.ActiveRoomCount,
        Code = t.Code, Name = t.Name, Description = t.Description, MaxAdults = t.MaxAdults, MaxChildren = t.MaxChildren,
        MaxOccupancy = t.MaxOccupancy, BaseOccupancy = t.BaseOccupancy, BaseRate = t.BaseRate, MinimumRate = t.MinimumRate,
        BedConfiguration = t.BedConfiguration, SizeSqm = t.SizeSqm, SortOrder = t.SortOrder, IsActive = t.IsActive,
        AmenityIds = t.AmenityIds.ToList(),
    };

    public T Fill<T>(T r) where T : RoomTypeFields => r with
    {
        Code = Code, Name = Name, Description = Description, MaxAdults = MaxAdults, MaxChildren = MaxChildren,
        MaxOccupancy = MaxOccupancy, BaseOccupancy = BaseOccupancy, BaseRate = BaseRate, MinimumRate = MinimumRate,
        BedConfiguration = BedConfiguration, SizeSqm = SizeSqm, SortOrder = SortOrder, AmenityIds = AmenityIds,
    };
}

// ---------- Amenities and attributes (one shape for both master lists) ----------

public enum MasterKind { Amenity, RoomAttribute }

public sealed record MasterIndexViewModel(MasterKind Kind, PagedViewModel<MasterRowViewModel> List, bool? IsActive, bool CanManage)
{
    public string Title => Kind == MasterKind.Amenity ? "Amenities" : "Room attributes";
    public string Singular => Kind == MasterKind.Amenity ? "amenity" : "attribute";
    public string Controller => Kind == MasterKind.Amenity ? "Amenities" : "RoomAttributes";
    public string ListId => Kind == MasterKind.Amenity ? "amenities-list" : "attributes-list";
    public string UsageLabel => Kind == MasterKind.Amenity ? "Room types" : "Rooms";
}

public sealed record MasterRowViewModel(Guid Id, string Code, string Name, string? Icon, int SortOrder, bool IsActive, int UsageCount);

public sealed class MasterFormViewModel
{
    public MasterKind Kind { get; set; }
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;

    [Required, StringLength(32), RegularExpression("^[A-Za-z0-9_-]+$", ErrorMessage = "Letters, digits, _ or - only.")]
    public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(64), RegularExpression("^[a-z0-9-]+$", ErrorMessage = "A Bootstrap Icons name, e.g. wifi.")]
    [Display(Name = "Icon (Bootstrap Icons name)")] public string? Icon { get; set; }
    [Range(0, 9999), Display(Name = "Sort order")] public int SortOrder { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    public string Controller => Kind == MasterKind.Amenity ? "Amenities" : "RoomAttributes";
    public string Singular => Kind == MasterKind.Amenity ? "amenity" : "room attribute";
}

// ---------- Rooms ----------

public sealed record RoomsIndexViewModel(
    PagedViewModel<RoomChipViewModel> List, RoomsFilterViewModel Filter,
    IReadOnlyList<SelectListItem> RoomTypes, IReadOnlyList<SelectListItem> Attributes,
    bool CanManage, bool CanSetStatus)
{
    public IEnumerable<IGrouping<int, RoomChipViewModel>> Floors => List.Items.GroupBy(r => r.Floor);
}

public sealed record RoomsFilterViewModel(int? Floor, Guid? RoomTypeId, RoomOperationalStatus? Status, Guid? AttributeId, bool? IsActive)
{
    public bool Any => Floor is not null || RoomTypeId is not null || Status is not null || AttributeId is not null || IsActive is not null;
}

public sealed record RoomChipViewModel(
    Guid Id, string RoomNumber, int Floor, string RoomTypeCode, string RoomTypeName, RoomOperationalStatus Status,
    string? StatusReason, DateOnly? StatusUntil, string Attributes, bool IsActive)
{
    public static RoomChipViewModel From(RoomListItem r) => new(r.Id, r.RoomNumber, r.Floor, r.RoomTypeCode, r.RoomTypeName, r.Status,
        r.StatusReason, r.StatusUntil, string.Join(", ", r.Attributes), r.IsActive);

    public string FloorLabel => FloorName(Floor);
    public static string FloorName(int floor) => floor switch { 0 => "Ground floor", < 0 => $"Basement {-floor}", _ => $"Floor {floor}" };
}

public static class RoomStatusDisplay
{
    public static string Label(RoomOperationalStatus s) => s switch
    {
        RoomOperationalStatus.OutOfOrder => "Out of order",
        RoomOperationalStatus.OutOfService => "Out of service",
        _ => "In service",
    };

    /// <summary>Bootstrap colour: green in service, red out of order, amber out of service.</summary>
    public static string Css(RoomOperationalStatus s) => s switch
    {
        RoomOperationalStatus.OutOfOrder => "danger",
        RoomOperationalStatus.OutOfService => "warning",
        _ => "success",
    };
}

public sealed class RoomFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;

    [Required, StringLength(16), RegularExpression("^[A-Za-z0-9-]+$", ErrorMessage = "Letters, digits or - only."), Display(Name = "Room number")]
    public string RoomNumber { get; set; } = string.Empty;
    [Range(-10, 200)] public int Floor { get; set; } = 1;
    [Required(ErrorMessage = "Select a room type."), Display(Name = "Room type")] public Guid? RoomTypeId { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    [Display(Name = "Attributes")] public List<Guid> AttributeIds { get; set; } = [];

    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> AttributeOptions { get; set; } = [];

    public static RoomFormViewModel From(RoomDetail r) => new()
    {
        Id = r.Id, Version = r.Version, RoomNumber = r.RoomNumber, Floor = r.Floor, RoomTypeId = r.RoomTypeId, Notes = r.Notes,
        IsActive = r.IsActive, AttributeIds = r.AttributeIds.ToList(),
    };

    public T Fill<T>(T r) where T : RoomFields => r with
    {
        RoomNumber = RoomNumber, Floor = Floor, RoomTypeId = RoomTypeId ?? Guid.Empty, Notes = Notes, AttributeIds = AttributeIds,
    };
}

public sealed class BulkRoomsFormViewModel
{
    [Range(-10, 200), Display(Name = "Floor from")] public int FloorFrom { get; set; } = 1;
    [Range(-10, 200), Display(Name = "Floor to")] public int FloorTo { get; set; } = 1;
    [Range(0, 999), Display(Name = "Number from")] public int NumberFrom { get; set; } = 1;
    [Range(0, 999), Display(Name = "Number to")] public int NumberTo { get; set; } = 10;
    [Required, StringLength(32)] public string Pattern { get; set; } = BulkCreateRoomsRequest.DefaultPattern;
    [Required(ErrorMessage = "Select a room type."), Display(Name = "Room type")] public Guid? RoomTypeId { get; set; }
    [Display(Name = "Attributes")] public List<Guid> AttributeIds { get; set; } = [];

    /// <summary>False on the first submit (preview); true once the user has seen the preview and confirms.</summary>
    public bool Confirm { get; set; }

    public IReadOnlyList<BulkRoomPreview> Preview { get; set; } = [];
    public int ConflictCount => Preview.Count(p => p.AlreadyExists);
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> AttributeOptions { get; set; } = [];

    public BulkCreateRoomsRequest ToRequest(bool dryRun) => new()
    {
        FloorFrom = FloorFrom, FloorTo = FloorTo, NumberFrom = NumberFrom, NumberTo = NumberTo, Pattern = Pattern,
        RoomTypeId = RoomTypeId ?? Guid.Empty, AttributeIds = AttributeIds, DryRun = dryRun,
    };
}

/// <summary>The status dialog: history plus a form for a new out-of-order / out-of-service period.</summary>
public sealed class RoomStatusFormViewModel
{
    public Guid RoomId { get; set; }
    public string RoomNumber { get; set; } = string.Empty;
    public RoomOperationalStatus CurrentStatus { get; set; }
    public DateOnly BusinessDate { get; set; }
    public bool CanSetStatus { get; set; }

    [Display(Name = "Status")] public RoomOperationalStatus Status { get; set; } = RoomOperationalStatus.OutOfOrder;
    [Display(Name = "From (business date)")] public DateOnly StartDate { get; set; }
    [Display(Name = "To (inclusive)")] public DateOnly EndDate { get; set; }
    [Required(ErrorMessage = "A reason is required."), StringLength(500)] public string? Reason { get; set; }

    public IReadOnlyList<RoomStatusPeriodDto> History { get; set; } = [];
}

public sealed class ReleaseStatusFormViewModel
{
    public Guid RoomId { get; set; }
    public Guid PeriodId { get; set; }
    public string RoomNumber { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    [StringLength(500)] public string? Note { get; set; }
}
