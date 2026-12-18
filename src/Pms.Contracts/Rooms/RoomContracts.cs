using System.Text.Json.Serialization;
using Pms.Contracts.Common;

namespace Pms.Contracts.Rooms;

/// <summary>Wire copy of the domain enum (serialised as a string).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomOperationalStatus>))]
public enum RoomOperationalStatus
{
    InService = 0,
    OutOfOrder = 1,
    OutOfService = 2,
}

// ---------- Room types ----------

/// <summary>GET /api/v1/room-types. sortBy: sortOrder (default) | code | name | baseRate. Filter: isActive.</summary>
public sealed class RoomTypeListQuery : ListQuery
{
    public bool? IsActive { get; set; }
}

public sealed record RoomTypeListItem(
    Guid Id, string Code, string Name, int MaxAdults, int MaxChildren, int MaxOccupancy, int BaseOccupancy,
    decimal BaseRate, decimal MinimumRate, string CurrencyCode, string? BedConfiguration, int SortOrder,
    int ActiveRoomCount, IReadOnlyList<string> Amenities, bool IsActive);

/// <summary>Fields shared by create and update. Rates are in the property currency.</summary>
public abstract record RoomTypeFields
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public int MaxAdults { get; init; }
    public int MaxChildren { get; init; }
    public int MaxOccupancy { get; init; }
    public int BaseOccupancy { get; init; }
    public decimal BaseRate { get; init; }
    /// <summary>Floor price: no rate may sell the type below it (ASSUMPTION for doc 7(b)(1)).</summary>
    public decimal MinimumRate { get; init; }
    public string? BedConfiguration { get; init; }
    public decimal? SizeSqm { get; init; }
    public int SortOrder { get; init; }
    public IReadOnlyList<Guid> AmenityIds { get; init; } = [];
}

public sealed record CreateRoomTypeRequest : RoomTypeFields;

public sealed record UpdateRoomTypeRequest : RoomTypeFields
{
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record RoomTypeDetail : RoomTypeFields
{
    public Guid Id { get; init; }
    public string CurrencyCode { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public int ActiveRoomCount { get; init; }
    public IReadOnlyList<OptionDto> Amenities { get; init; } = [];
    public uint Version { get; init; }
}

// ---------- Amenities and room attributes (master lists) ----------

/// <summary>GET /api/v1/amenities and /api/v1/room-attributes. sortBy: sortOrder (default) | code | name. Filter: isActive.</summary>
public sealed class MasterListQuery : ListQuery
{
    public bool? IsActive { get; set; }
}

public sealed record AmenityItem(Guid Id, string Code, string Name, string? Icon, int SortOrder, bool IsActive, int UsageCount, uint Version);
public sealed record AmenityRequest(string Code, string Name, string? Icon, int SortOrder, bool IsActive = true, uint Version = 0);

public sealed record RoomAttributeItem(Guid Id, string Code, string Name, int SortOrder, bool IsActive, int UsageCount, uint Version);
public sealed record RoomAttributeRequest(string Code, string Name, int SortOrder, bool IsActive = true, uint Version = 0);

// ---------- Rooms ----------

/// <summary>
/// GET /api/v1/rooms. sortBy: floor (default: floor, then room number) | roomNumber | roomType.
/// Filters: floor, roomTypeId, status (on the current business date), attributeId, isActive.
/// </summary>
public sealed class RoomListQuery : ListQuery
{
    public int? Floor { get; set; }
    public Guid? RoomTypeId { get; set; }
    public RoomOperationalStatus? Status { get; set; }
    public Guid? AttributeId { get; set; }
    public bool? IsActive { get; set; }
}

public sealed record RoomListItem(
    Guid Id, string RoomNumber, int Floor, Guid RoomTypeId, string RoomTypeCode, string RoomTypeName,
    RoomOperationalStatus Status, string? StatusReason, DateOnly? StatusUntil,
    IReadOnlyList<string> Attributes, bool IsActive);

public abstract record RoomFields
{
    public string RoomNumber { get; init; } = string.Empty;
    public int Floor { get; init; }
    public Guid RoomTypeId { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<Guid> AttributeIds { get; init; } = [];
}

public sealed record CreateRoomRequest : RoomFields;

public sealed record UpdateRoomRequest : RoomFields
{
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record RoomDetail : RoomFields
{
    public Guid Id { get; init; }
    public string RoomTypeName { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public RoomOperationalStatus Status { get; init; }
    public DateOnly BusinessDate { get; init; }
    public IReadOnlyList<OptionDto> Attributes { get; init; } = [];
    public uint Version { get; init; }
}

/// <summary>
/// POST /api/v1/rooms/bulk. Creates one room per (floor, number) pair. Pattern tokens: {floor}, {n}, {nn}, {nnn}
/// (number zero-padded to 1–3 digits). Default "{floor}{nn}": floor 1, number 5 => "105". At most 500 rooms.
/// All or nothing: if any number already exists nothing is created (409). DryRun returns the preview only.
/// </summary>
public sealed record BulkCreateRoomsRequest
{
    public int FloorFrom { get; init; }
    public int FloorTo { get; init; }
    public int NumberFrom { get; init; }
    public int NumberTo { get; init; }
    public string Pattern { get; init; } = DefaultPattern;
    public Guid RoomTypeId { get; init; }
    public IReadOnlyList<Guid> AttributeIds { get; init; } = [];
    public bool DryRun { get; init; }

    public const string DefaultPattern = "{floor}{nn}";
    public const int MaxRooms = 500;
}

public sealed record BulkRoomPreview(string RoomNumber, int Floor, bool AlreadyExists);

public sealed record BulkCreateRoomsResponse(IReadOnlyList<BulkRoomPreview> Rooms, int CreatedCount, bool DryRun);

// ---------- Operational status periods ----------

/// <summary>POST /api/v1/rooms/{id}/status-periods. Dates are inclusive business dates; the start cannot be in the past.</summary>
public sealed record SetRoomStatusRequest(RoomOperationalStatus Status, DateOnly StartDate, DateOnly EndDate, string Reason);

/// <summary>POST /api/v1/rooms/{id}/status-periods/{periodId}/release: back in service from today's business date.</summary>
public sealed record ReleaseRoomStatusRequest(string? Note);

public sealed record RoomStatusPeriodDto(
    Guid Id, RoomOperationalStatus Status, DateOnly StartDate, DateOnly EndDate, string Reason,
    bool IsCancelled, bool IsCurrent, bool IsOver, DateTime CreatedAtUtc, string? CreatedByName,
    DateTime? ReleasedAtUtc, string? ReleaseNote);
