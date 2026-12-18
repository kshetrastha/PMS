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
using Pms.Domain.Common;
using Pms.Domain.Rooms;

namespace Pms.Application.Features.Rooms;

// ---------- Queries ----------

public sealed record GetRoomTypesQuery : PagedQuery, IRequest<PagedResponse<RoomTypeListItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rooms.Read;

    public static readonly SortMap<RoomType> Sorts = new("sortOrder",
        SortMap<RoomType>.Key("sortOrder", t => t.SortOrder).Then(t => t.Name),
        SortMap<RoomType>.Key("code", t => t.Code),
        SortMap<RoomType>.Key("name", t => t.Name),
        SortMap<RoomType>.Key("baseRate", t => t.BaseRate.Amount));
}

internal sealed class GetRoomTypesQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetRoomTypesQuery, PagedResponse<RoomTypeListItem>>
{
    public async Task<PagedResponse<RoomTypeListItem>> Handle(GetRoomTypesQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var types = db.RoomTypes.AsNoTracking();
        if (request.IsActive is { } active) types = types.Where(t => t.IsActive == active);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            types = types.Where(x => x.Code.ToLower().Contains(t) || x.Name.ToLower().Contains(t));
        }

        return await GetRoomTypesQuery.Sorts.Apply(types, request)
            .Select(x => new RoomTypeListItem(
                x.Id, x.Code, x.Name, x.MaxAdults, x.MaxChildren, x.MaxOccupancy, x.BaseOccupancy,
                x.BaseRate.Amount, x.MinimumRate.Amount, x.BaseRate.CurrencyCode, x.BedConfiguration, x.SortOrder,
                db.Rooms.Count(r => r.RoomTypeId == x.Id && r.IsActive),
                db.RoomTypeAmenities.Where(l => l.RoomTypeId == x.Id)
                    .Join(db.Amenities, l => l.AmenityId, a => a.Id, (_, a) => a)
                    .OrderBy(a => a.SortOrder).ThenBy(a => a.Name).Select(a => a.Name).ToList(),
                x.IsActive))
            .ToPagedResultAsync(request, cancellationToken);
    }
}

public sealed record GetRoomTypeQuery(Guid Id) : IRequest<RoomTypeDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Read;
}

internal sealed class GetRoomTypeQueryHandler(IPmsDbContext db) : IRequestHandler<GetRoomTypeQuery, RoomTypeDetail>
{
    public async Task<RoomTypeDetail> Handle(GetRoomTypeQuery request, CancellationToken cancellationToken)
    {
        var t = await db.RoomTypes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Room type", request.Id);
        var amenities = await db.RoomTypeAmenities.Where(l => l.RoomTypeId == t.Id)
            .Join(db.Amenities, l => l.AmenityId, a => a.Id, (_, a) => a)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name)
            .Select(a => new OptionDto(a.Id, a.Name)).ToListAsync(cancellationToken);
        var activeRooms = await db.Rooms.CountAsync(r => r.RoomTypeId == t.Id && r.IsActive, cancellationToken);

        return new RoomTypeDetail
        {
            Id = t.Id, Code = t.Code, Name = t.Name, Description = t.Description,
            MaxAdults = t.MaxAdults, MaxChildren = t.MaxChildren, MaxOccupancy = t.MaxOccupancy, BaseOccupancy = t.BaseOccupancy,
            BaseRate = t.BaseRate.Amount, MinimumRate = t.MinimumRate.Amount, CurrencyCode = t.BaseRate.CurrencyCode,
            BedConfiguration = t.BedConfiguration, SizeSqm = t.SizeSqm, SortOrder = t.SortOrder,
            AmenityIds = amenities.Select(a => a.Id).ToList(), Amenities = amenities,
            IsActive = t.IsActive, ActiveRoomCount = activeRooms, Version = t.Version,
        };
    }
}

// ---------- Commands ----------

public sealed record CreateRoomTypeCommand : RoomTypeFields, IRequest<Guid>, IRequirePermission
{
    public CreateRoomTypeCommand(RoomTypeFields fields) : base(fields) { }
    public string RequiredPermission => Permissions.Rooms.Manage;
}

public sealed record UpdateRoomTypeCommand : RoomTypeFields, IRequest, IRequirePermission
{
    public UpdateRoomTypeCommand(Guid id, UpdateRoomTypeRequest request) : base(request)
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

internal abstract class RoomTypeFieldsValidator<T> : AbstractValidator<T> where T : RoomTypeFields
{
    protected RoomTypeFieldsValidator(IPmsDbContext db, Func<T, Guid?> selfId)
    {
        RuleFor(x => x.Code).NotEmpty().Matches("^[A-Za-z0-9_-]{1,16}$").WithMessage("Code must be 1–16 letters, digits, _ or -.")
            .MustAsync(async (x, code, ct) =>
            {
                var id = selfId(x);
                var normalized = code.Trim().ToUpper();
                return !await db.RoomTypes.AnyAsync(t => t.Code == normalized && t.Id != id, ct);
            })
            .WithMessage("Another room type already uses this code.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.BedConfiguration).MaximumLength(128);
        RuleFor(x => x.MaxAdults).InclusiveBetween(1, RoomCapacity.Limit);
        RuleFor(x => x.MaxChildren).InclusiveBetween(0, RoomCapacity.Limit);
        RuleFor(x => x.MaxOccupancy).InclusiveBetween(1, RoomCapacity.Limit)
            .Must((x, occ) => occ <= x.MaxAdults + x.MaxChildren).WithMessage("Max occupancy cannot exceed max adults plus max children.");
        RuleFor(x => x.BaseOccupancy).GreaterThanOrEqualTo(1)
            .Must((x, b) => b <= x.MaxOccupancy).WithMessage("Base occupancy cannot exceed max occupancy.");
        RuleFor(x => x.BaseRate).GreaterThanOrEqualTo(0).LessThan(100_000_000m).PrecisionScale(18, 2, true);
        RuleFor(x => x.MinimumRate).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true)
            .Must((x, min) => min <= x.BaseRate).WithMessage("The minimum rate cannot be higher than the base rate.");
        RuleFor(x => x.SizeSqm).GreaterThan(0).LessThan(100_000m).When(x => x.SizeSqm is not null);
        RuleFor(x => x.SortOrder).InclusiveBetween(0, 9999);
    }
}

internal sealed class CreateRoomTypeCommandValidator(IPmsDbContext db) : RoomTypeFieldsValidator<CreateRoomTypeCommand>(db, _ => null);

internal sealed class UpdateRoomTypeCommandValidator(IPmsDbContext db) : RoomTypeFieldsValidator<UpdateRoomTypeCommand>(db, x => x.Id);

internal sealed class CreateRoomTypeCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<CreateRoomTypeCommand, Guid>
{
    public async Task<Guid> Handle(CreateRoomTypeCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var currency = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.CurrencyCode).SingleAsync(cancellationToken);

        var type = new RoomType(propertyId, request.Code, request.Name,
            RoomTypeMapping.Capacity(request), new Money(request.BaseRate, currency), new Money(request.MinimumRate, currency));
        type.SetDetails(request.Description, request.BedConfiguration, request.SizeSqm, request.SortOrder);
        type.SetAmenities(await RoomTypeMapping.ExistingAmenityIds(db, request.AmenityIds, cancellationToken));
        db.RoomTypes.Add(type);
        await db.SaveChangesAsync(cancellationToken);
        return type.Id;
    }
}

internal sealed class UpdateRoomTypeCommandHandler(IPmsDbContext db) : IRequestHandler<UpdateRoomTypeCommand>
{
    public async Task Handle(UpdateRoomTypeCommand request, CancellationToken cancellationToken)
    {
        var type = await db.RoomTypes.Include(t => t.Amenities).SingleOrDefaultAsync(t => t.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Room type", request.Id);
        if (type.Version != request.Version)
            throw new ConflictException("This room type was changed by someone else. Reload and try again.");

        if (!request.IsActive && type.IsActive)
        {
            var activeRooms = await db.Rooms.CountAsync(r => r.RoomTypeId == type.Id && r.IsActive, cancellationToken);
            if (activeRooms > 0)
                throw new ConflictException(
                    $"Room type {type.Code} still has {activeRooms} active room{(activeRooms == 1 ? "" : "s")}. Move them to another type or deactivate them first.");
        }

        var currency = type.BaseRate.CurrencyCode;
        type.SetIdentity(request.Code, request.Name);
        type.SetCapacity(RoomTypeMapping.Capacity(request));
        type.SetRates(new Money(request.BaseRate, currency), new Money(request.MinimumRate, currency));
        type.SetDetails(request.Description, request.BedConfiguration, request.SizeSqm, request.SortOrder);
        type.SetAmenities(await RoomTypeMapping.ExistingAmenityIds(db, request.AmenityIds, cancellationToken, type.Amenities.Select(a => a.AmenityId).ToList()));
        if (request.IsActive) type.Activate(); else type.Deactivate();

        await db.SaveChangesAsync(cancellationToken);
    }
}

internal static class RoomTypeMapping
{
    public static RoomCapacity Capacity(RoomTypeFields f) => new(f.MaxAdults, f.MaxChildren, f.MaxOccupancy, f.BaseOccupancy);

    /// <summary>
    /// All ids must be amenities of the selected property (the query filter hides others). Inactive amenities may stay on a
    /// type that already has them but cannot be newly added.
    /// </summary>
    public static async Task<List<Guid>> ExistingAmenityIds(IPmsDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct, IReadOnlyCollection<Guid>? current = null)
    {
        var wanted = ids.Distinct().ToList();
        var kept = (current ?? []).ToList();
        var found = await db.Amenities.Where(a => wanted.Contains(a.Id) && (a.IsActive || kept.Contains(a.Id))).Select(a => a.Id).ToListAsync(ct);
        if (found.Count != wanted.Count)
            throw PropertyRules.Invalid(nameof(RoomTypeFields.AmenityIds), "Unknown or inactive amenity.");
        return found;
    }
}
