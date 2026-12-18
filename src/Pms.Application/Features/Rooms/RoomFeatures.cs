using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Contracts.Common;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Domain.Rooms;
using DomainStatus = Pms.Domain.Rooms.RoomOperationalStatus;
using WireStatus = Pms.Contracts.Rooms.RoomOperationalStatus;

namespace Pms.Application.Features.Rooms;

// ---------- List ----------

public sealed record GetRoomsQuery : PagedQuery, IRequest<PagedResponse<RoomListItem>>, IRequirePermission
{
    public int? Floor { get; init; }
    public Guid? RoomTypeId { get; init; }
    public WireStatus? Status { get; init; }
    public Guid? AttributeId { get; init; }
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rooms.Read;

    /// <summary>Default: floor, then room number (the rooms grid groups by floor).</summary>
    public static readonly SortMap<RoomRow> Sorts = new("floor",
        SortMap<RoomRow>.Key("floor", r => r.Floor).Then(r => r.RoomNumber),
        SortMap<RoomRow>.Key("roomNumber", r => r.RoomNumber),
        SortMap<RoomRow>.Key("roomType", r => r.RoomTypeSortOrder).Then(r => r.RoomTypeName).Then(r => r.RoomNumber));
}

/// <summary>Database projection of a room for list queries (sorted and paged in SQL).</summary>
public sealed class RoomRow
{
    public Guid Id { get; init; }
    public string RoomNumber { get; init; } = default!;
    public int Floor { get; init; }
    public Guid RoomTypeId { get; init; }
    public string RoomTypeCode { get; init; } = default!;
    public string RoomTypeName { get; init; } = default!;
    public int RoomTypeSortOrder { get; init; }
    public bool IsActive { get; init; }
    public DomainStatus? PeriodStatus { get; init; }
    public string? PeriodReason { get; init; }
    public DateOnly? PeriodEnd { get; init; }
}

internal sealed class GetRoomsQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDates)
    : IRequestHandler<GetRoomsQuery, PagedResponse<RoomListItem>>
{
    public async Task<PagedResponse<RoomListItem>> Handle(GetRoomsQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var today = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);

        var rooms = db.Rooms.AsNoTracking();
        if (request.IsActive is { } active) rooms = rooms.Where(r => r.IsActive == active);
        if (request.Floor is { } floor) rooms = rooms.Where(r => r.Floor == floor);
        if (request.RoomTypeId is { } typeId) rooms = rooms.Where(r => r.RoomTypeId == typeId);
        if (request.AttributeId is { } attrId) rooms = rooms.Where(r => r.Attributes.Any(a => a.RoomAttributeId == attrId));
        if (request.Term is { } term)
        {
            var t = term.ToUpper();
            rooms = rooms.Where(r => r.RoomNumber.Contains(t));
        }

        var current = db.RoomStatusPeriods.Where(p => !p.IsCancelled && p.StartDate <= today && p.EndDate >= today);
        switch (request.Status)
        {
            case WireStatus.InService:
                rooms = rooms.Where(r => !current.Any(p => p.RoomId == r.Id));
                break;
            case { } s:
                var wanted = (DomainStatus)(int)s;
                rooms = rooms.Where(r => current.Any(p => p.RoomId == r.Id && p.Status == wanted));
                break;
        }

        var rows = rooms.Join(db.RoomTypes, r => r.RoomTypeId, t => t.Id, (r, t) => new RoomRow
        {
            Id = r.Id, RoomNumber = r.RoomNumber, Floor = r.Floor, IsActive = r.IsActive,
            RoomTypeId = t.Id, RoomTypeCode = t.Code, RoomTypeName = t.Name, RoomTypeSortOrder = t.SortOrder,
            PeriodStatus = current.Where(p => p.RoomId == r.Id).Select(p => (DomainStatus?)p.Status).FirstOrDefault(),
            PeriodReason = current.Where(p => p.RoomId == r.Id).Select(p => p.Reason).FirstOrDefault(),
            PeriodEnd = current.Where(p => p.RoomId == r.Id).Select(p => (DateOnly?)p.EndDate).FirstOrDefault(),
        });

        var page = await GetRoomsQuery.Sorts.Apply(rows, request).ToPagedResultAsync(request, cancellationToken);

        var ids = page.Items.Select(r => r.Id).ToList();
        var attributes = (await db.RoomRoomAttributes.Where(l => ids.Contains(l.RoomId))
                .Join(db.RoomAttributes, l => l.RoomAttributeId, a => a.Id, (l, a) => new { l.RoomId, a.Name, a.SortOrder })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.RoomId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.OrderBy(x => x.SortOrder).ThenBy(x => x.Name).Select(x => x.Name).ToList());

        return page.Map(r => new RoomListItem(
            r.Id, r.RoomNumber, r.Floor, r.RoomTypeId, r.RoomTypeCode, r.RoomTypeName,
            r.PeriodStatus is { } ps ? (WireStatus)(int)ps : WireStatus.InService, r.PeriodReason, r.PeriodEnd,
            attributes.GetValueOrDefault(r.Id) ?? [], r.IsActive));
    }
}

// ---------- Detail ----------

public sealed record GetRoomQuery(Guid Id) : IRequest<RoomDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Read;
}

internal sealed class GetRoomQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDates)
    : IRequestHandler<GetRoomQuery, RoomDetail>
{
    public async Task<RoomDetail> Handle(GetRoomQuery request, CancellationToken cancellationToken)
    {
        var today = await businessDates.GetBusinessDateAsync(currentUser.RequireProperty(), cancellationToken);
        var room = await db.Rooms.AsNoTracking().SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Room", request.Id);
        var typeName = await db.RoomTypes.Where(t => t.Id == room.RoomTypeId).Select(t => t.Name).SingleAsync(cancellationToken);
        var attributes = await db.RoomRoomAttributes.Where(l => l.RoomId == room.Id)
            .Join(db.RoomAttributes, l => l.RoomAttributeId, a => a.Id, (_, a) => a)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name)
            .Select(a => new OptionDto(a.Id, a.Name)).ToListAsync(cancellationToken);
        var status = await db.RoomStatusPeriods
            .Where(p => p.RoomId == room.Id && !p.IsCancelled && p.StartDate <= today && p.EndDate >= today)
            .Select(p => (DomainStatus?)p.Status).FirstOrDefaultAsync(cancellationToken);

        return new RoomDetail
        {
            Id = room.Id, RoomNumber = room.RoomNumber, Floor = room.Floor, RoomTypeId = room.RoomTypeId, RoomTypeName = typeName,
            Notes = room.Notes, IsActive = room.IsActive, Version = room.Version,
            AttributeIds = attributes.Select(a => a.Id).ToList(), Attributes = attributes,
            Status = status is { } s ? (WireStatus)(int)s : WireStatus.InService, BusinessDate = today,
        };
    }
}

// ---------- Create / update ----------

public sealed record CreateRoomCommand : RoomFields, IRequest<Guid>, IRequirePermission
{
    public CreateRoomCommand(RoomFields fields) : base(fields) { }
    public string RequiredPermission => Permissions.Rooms.Manage;
}

public sealed record UpdateRoomCommand : RoomFields, IRequest, IRequirePermission
{
    public UpdateRoomCommand(Guid id, UpdateRoomRequest request) : base(request)
    {
        Id = id;
        IsActive = request.IsActive;
        Version = request.Version;
    }

    public Guid Id { get; init; }
    public bool IsActive { get; init; }
    public uint Version { get; init; }
    public string RequiredPermission => Permissions.Rooms.Manage;
}

internal static class RoomRules
{
    public const int MinFloor = -10;
    public const int MaxFloor = 200;
    public const string NumberPattern = "^[A-Za-z0-9-]{1,16}$";
    public const string NumberMessage = "Room number must be 1–16 letters, digits or -.";
}

internal abstract class RoomFieldsValidator<T> : AbstractValidator<T> where T : RoomFields
{
    protected RoomFieldsValidator(IPmsDbContext db, Func<T, Guid?> selfId)
    {
        RuleFor(x => x.RoomNumber).NotEmpty().Matches(RoomRules.NumberPattern).WithMessage(RoomRules.NumberMessage)
            .MustAsync(async (x, number, ct) =>
            {
                var id = selfId(x);
                var normalized = number.Trim().ToUpper();
                return !await db.Rooms.AnyAsync(r => r.RoomNumber == normalized && r.Id != id, ct);
            })
            .WithMessage("Room number already exists in this property.");
        RuleFor(x => x.Floor).InclusiveBetween(RoomRules.MinFloor, RoomRules.MaxFloor);
        RuleFor(x => x.RoomTypeId).NotEmpty().WithMessage("Select a room type.");
        RuleFor(x => x.Notes).MaximumLength(2000);
    }
}

internal sealed class CreateRoomCommandValidator(IPmsDbContext db) : RoomFieldsValidator<CreateRoomCommand>(db, _ => null);

internal sealed class UpdateRoomCommandValidator(IPmsDbContext db) : RoomFieldsValidator<UpdateRoomCommand>(db, x => x.Id);

internal sealed class CreateRoomCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<CreateRoomCommand, Guid>
{
    public async Task<Guid> Handle(CreateRoomCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        await RoomMapping.RequireActiveType(db, request.RoomTypeId, cancellationToken);
        var room = new Room(propertyId, request.RoomNumber, request.Floor, request.RoomTypeId);
        room.Update(request.RoomNumber, request.Floor, request.RoomTypeId, request.Notes);
        room.SetAttributes(await RoomMapping.ExistingAttributeIds(db, request.AttributeIds, cancellationToken));
        db.Rooms.Add(room);
        await db.SaveChangesAsync(cancellationToken);
        return room.Id;
    }
}

internal sealed class UpdateRoomCommandHandler(IPmsDbContext db) : IRequestHandler<UpdateRoomCommand>
{
    public async Task Handle(UpdateRoomCommand request, CancellationToken cancellationToken)
    {
        var room = await db.Rooms.Include(r => r.Attributes).SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Room", request.Id);
        if (room.Version != request.Version)
            throw new ConflictException("This room was changed by someone else. Reload and try again.");

        // Moving to another type, or reactivating, needs an active type; an inactive room may keep a retired type.
        if (request.RoomTypeId != room.RoomTypeId || (request.IsActive && !room.IsActive))
            await RoomMapping.RequireActiveType(db, request.RoomTypeId, cancellationToken);

        room.Update(request.RoomNumber, request.Floor, request.RoomTypeId, request.Notes);
        room.SetAttributes(await RoomMapping.ExistingAttributeIds(db, request.AttributeIds, cancellationToken, room.Attributes.Select(a => a.RoomAttributeId).ToList()));
        room.SetActive(request.IsActive);
        await db.SaveChangesAsync(cancellationToken);
    }
}

internal static class RoomMapping
{
    public static async Task RequireActiveType(IPmsDbContext db, Guid roomTypeId, CancellationToken ct)
    {
        if (!await db.RoomTypes.AnyAsync(t => t.Id == roomTypeId && t.IsActive, ct))
            throw PropertyRules.Invalid(nameof(RoomFields.RoomTypeId), "Select an active room type.");
    }

    /// <summary>Attributes of the selected property; inactive ones may stay on a room that has them but cannot be newly added.</summary>
    public static async Task<List<Guid>> ExistingAttributeIds(IPmsDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct, IReadOnlyCollection<Guid>? current = null)
    {
        var wanted = ids.Distinct().ToList();
        var kept = (current ?? []).ToList();
        var found = await db.RoomAttributes.Where(a => wanted.Contains(a.Id) && (a.IsActive || kept.Contains(a.Id))).Select(a => a.Id).ToListAsync(ct);
        if (found.Count != wanted.Count)
            throw PropertyRules.Invalid(nameof(RoomFields.AttributeIds), "Unknown or inactive room attribute.");
        return found;
    }
}

// ---------- Bulk create ----------

public sealed record BulkCreateRoomsCommand(BulkCreateRoomsRequest Data) : IRequest<BulkCreateRoomsResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Manage;
}

internal sealed class BulkCreateRoomsCommandValidator : AbstractValidator<BulkCreateRoomsCommand>
{
    public BulkCreateRoomsCommandValidator()
    {
        RuleFor(x => x.Data.FloorFrom).InclusiveBetween(RoomRules.MinFloor, RoomRules.MaxFloor).OverridePropertyName(nameof(BulkCreateRoomsRequest.FloorFrom));
        RuleFor(x => x.Data.FloorTo).InclusiveBetween(RoomRules.MinFloor, RoomRules.MaxFloor)
            .GreaterThanOrEqualTo(x => x.Data.FloorFrom).WithMessage("'Floor to' must be at least 'Floor from'.")
            .OverridePropertyName(nameof(BulkCreateRoomsRequest.FloorTo));
        RuleFor(x => x.Data.NumberFrom).InclusiveBetween(0, 999).OverridePropertyName(nameof(BulkCreateRoomsRequest.NumberFrom));
        RuleFor(x => x.Data.NumberTo).InclusiveBetween(0, 999)
            .GreaterThanOrEqualTo(x => x.Data.NumberFrom).WithMessage("'Number to' must be at least 'Number from'.")
            .OverridePropertyName(nameof(BulkCreateRoomsRequest.NumberTo));
        RuleFor(x => x.Data.Pattern).NotEmpty().MaximumLength(32)
            .Must(p => p.Contains("{n}") || p.Contains("{nn}") || p.Contains("{nnn}"))
            .WithMessage("The pattern must contain {n}, {nn} or {nnn}.")
            .OverridePropertyName(nameof(BulkCreateRoomsRequest.Pattern));
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().WithMessage("Select a room type.").OverridePropertyName(nameof(BulkCreateRoomsRequest.RoomTypeId));
        RuleFor(x => x.Data)
            .Must(d => (long)(d.FloorTo - d.FloorFrom + 1) * (d.NumberTo - d.NumberFrom + 1) <= BulkCreateRoomsRequest.MaxRooms)
            .When(x => x.Data.FloorTo >= x.Data.FloorFrom && x.Data.NumberTo >= x.Data.NumberFrom)
            .WithMessage($"At most {BulkCreateRoomsRequest.MaxRooms} rooms can be created at once.")
            .OverridePropertyName(string.Empty);
    }
}

internal sealed class BulkCreateRoomsCommandHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<BulkCreateRoomsCommand, BulkCreateRoomsResponse>
{
    public async Task<BulkCreateRoomsResponse> Handle(BulkCreateRoomsCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        await RoomMapping.RequireActiveType(db, d.RoomTypeId, cancellationToken);
        var attributeIds = await RoomMapping.ExistingAttributeIds(db, d.AttributeIds, cancellationToken);

        var planned = Generate(d);
        var numbers = planned.Select(p => p.Number).ToList();
        var existing = (await db.Rooms.Where(r => numbers.Contains(r.RoomNumber)).Select(r => r.RoomNumber).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var preview = planned.Select(p => new BulkRoomPreview(p.Number, p.Floor, existing.Contains(p.Number))).ToList();

        if (d.DryRun) return new BulkCreateRoomsResponse(preview, 0, true);
        if (existing.Count > 0)
            throw new ConflictException($"These room numbers already exist, so nothing was created: {string.Join(", ", existing.Order().Take(20))}{(existing.Count > 20 ? " …" : "")}.");

        foreach (var (number, floor) in planned)
        {
            var room = new Room(propertyId, number, floor, d.RoomTypeId);
            room.SetAttributes(attributeIds);
            db.Rooms.Add(room);
        }
        await db.SaveChangesAsync(cancellationToken);
        return new BulkCreateRoomsResponse(preview, planned.Count, false);
    }

    /// <summary>Expands the pattern; rejects invalid or duplicate numbers.</summary>
    internal static List<(string Number, int Floor)> Generate(BulkCreateRoomsRequest d)
    {
        var result = new List<(string, int)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var floor = d.FloorFrom; floor <= d.FloorTo; floor++)
        for (var n = d.NumberFrom; n <= d.NumberTo; n++)
        {
            var number = d.Pattern
                .Replace("{floor}", floor.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{nnn}", n.ToString("000"))
                .Replace("{nn}", n.ToString("00"))
                .Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Trim().ToUpperInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(number, RoomRules.NumberPattern))
                throw PropertyRules.Invalid(nameof(BulkCreateRoomsRequest.Pattern), $"The pattern produces an invalid room number: '{number}'. {RoomRules.NumberMessage}");
            if (!seen.Add(number))
                throw PropertyRules.Invalid(nameof(BulkCreateRoomsRequest.Pattern), $"The pattern produces room {number} more than once. Include {{floor}} in the pattern.");
            result.Add((number, floor));
        }
        return result;
    }
}
