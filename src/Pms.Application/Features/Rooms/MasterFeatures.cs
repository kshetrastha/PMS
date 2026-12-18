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

namespace Pms.Application.Features.Rooms;

// Amenities (doc 7(c)) and room attributes (doc 7(d)): per-property master lists, soft-deleted only.

internal static class MasterRules
{
    public const string CodePattern = "^[A-Za-z0-9_-]{1,32}$";
    public const string CodeMessage = "Code must be 1–32 letters, digits, _ or -.";
}

// ---------- Amenities ----------

public sealed record GetAmenitiesQuery : PagedQuery, IRequest<PagedResponse<AmenityItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rooms.Read;

    public static readonly SortMap<Amenity> Sorts = new("sortOrder",
        SortMap<Amenity>.Key("sortOrder", a => a.SortOrder).Then(a => a.Name),
        SortMap<Amenity>.Key("code", a => a.Code),
        SortMap<Amenity>.Key("name", a => a.Name));
}

internal sealed class GetAmenitiesQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAmenitiesQuery, PagedResponse<AmenityItem>>
{
    public async Task<PagedResponse<AmenityItem>> Handle(GetAmenitiesQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.Amenities.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(a => a.IsActive == active);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            q = q.Where(a => a.Code.ToLower().Contains(t) || a.Name.ToLower().Contains(t));
        }

        return await GetAmenitiesQuery.Sorts.Apply(q, request)
            .Select(a => new AmenityItem(a.Id, a.Code, a.Name, a.Icon, a.SortOrder, a.IsActive,
                db.RoomTypeAmenities.Count(l => l.AmenityId == a.Id), a.Version))
            .ToPagedResultAsync(request, cancellationToken);
    }
}

public sealed record GetAmenityQuery(Guid Id) : IRequest<AmenityItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Read;
}

internal sealed class GetAmenityQueryHandler(IPmsDbContext db) : IRequestHandler<GetAmenityQuery, AmenityItem>
{
    public async Task<AmenityItem> Handle(GetAmenityQuery request, CancellationToken cancellationToken) =>
        await db.Amenities.AsNoTracking().Where(a => a.Id == request.Id)
            .Select(a => new AmenityItem(a.Id, a.Code, a.Name, a.Icon, a.SortOrder, a.IsActive,
                db.RoomTypeAmenities.Count(l => l.AmenityId == a.Id), a.Version))
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("Amenity", request.Id);
}

/// <summary>Create (Id null) or update an amenity.</summary>
public sealed record SaveAmenityCommand(Guid? Id, AmenityRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Manage;
}

internal sealed class SaveAmenityCommandValidator : AbstractValidator<SaveAmenityCommand>
{
    public SaveAmenityCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).NotEmpty().Matches(MasterRules.CodePattern).WithMessage(MasterRules.CodeMessage)
            .MustAsync(async (x, code, ct) => !await db.Amenities.AnyAsync(a => a.Code == code.Trim().ToUpper() && a.Id != x.Id, ct))
            .WithMessage("Another amenity already uses this code.")
            .OverridePropertyName(nameof(AmenityRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(AmenityRequest.Name));
        RuleFor(x => x.Data.Icon).Matches("^[a-z0-9-]{1,64}$").When(x => !string.IsNullOrWhiteSpace(x.Data.Icon))
            .WithMessage("Use a Bootstrap Icons name such as wifi or cup-hot.").OverridePropertyName(nameof(AmenityRequest.Icon));
        RuleFor(x => x.Data.SortOrder).InclusiveBetween(0, 9999).OverridePropertyName(nameof(AmenityRequest.SortOrder));
    }
}

internal sealed class SaveAmenityCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveAmenityCommand, Guid>
{
    public async Task<Guid> Handle(SaveAmenityCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        Amenity amenity;
        if (request.Id is { } id)
        {
            amenity = await db.Amenities.SingleOrDefaultAsync(a => a.Id == id, cancellationToken) ?? throw new NotFoundException("Amenity", id);
            if (amenity.Version != d.Version) throw new ConflictException("This amenity was changed by someone else. Reload and try again.");
            amenity.Update(d.Code, d.Name, d.Icon, d.SortOrder);
            amenity.SetActive(d.IsActive);
        }
        else
        {
            amenity = new Amenity(currentUser.RequireProperty(), d.Code, d.Name, d.Icon, d.SortOrder);
            db.Amenities.Add(amenity);
        }

        await db.SaveChangesAsync(cancellationToken);
        return amenity.Id;
    }
}

// ---------- Room attributes ----------

public sealed record GetRoomAttributesQuery : PagedQuery, IRequest<PagedResponse<RoomAttributeItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rooms.Read;

    public static readonly SortMap<RoomAttribute> Sorts = new("sortOrder",
        SortMap<RoomAttribute>.Key("sortOrder", a => a.SortOrder).Then(a => a.Name),
        SortMap<RoomAttribute>.Key("code", a => a.Code),
        SortMap<RoomAttribute>.Key("name", a => a.Name));
}

internal sealed class GetRoomAttributesQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetRoomAttributesQuery, PagedResponse<RoomAttributeItem>>
{
    public async Task<PagedResponse<RoomAttributeItem>> Handle(GetRoomAttributesQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.RoomAttributes.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(a => a.IsActive == active);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            q = q.Where(a => a.Code.ToLower().Contains(t) || a.Name.ToLower().Contains(t));
        }

        return await GetRoomAttributesQuery.Sorts.Apply(q, request)
            .Select(a => new RoomAttributeItem(a.Id, a.Code, a.Name, a.SortOrder, a.IsActive,
                db.RoomRoomAttributes.Count(l => l.RoomAttributeId == a.Id), a.Version))
            .ToPagedResultAsync(request, cancellationToken);
    }
}

public sealed record GetRoomAttributeQuery(Guid Id) : IRequest<RoomAttributeItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Read;
}

internal sealed class GetRoomAttributeQueryHandler(IPmsDbContext db) : IRequestHandler<GetRoomAttributeQuery, RoomAttributeItem>
{
    public async Task<RoomAttributeItem> Handle(GetRoomAttributeQuery request, CancellationToken cancellationToken) =>
        await db.RoomAttributes.AsNoTracking().Where(a => a.Id == request.Id)
            .Select(a => new RoomAttributeItem(a.Id, a.Code, a.Name, a.SortOrder, a.IsActive,
                db.RoomRoomAttributes.Count(l => l.RoomAttributeId == a.Id), a.Version))
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("Room attribute", request.Id);
}

public sealed record SaveRoomAttributeCommand(Guid? Id, RoomAttributeRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Manage;
}

internal sealed class SaveRoomAttributeCommandValidator : AbstractValidator<SaveRoomAttributeCommand>
{
    public SaveRoomAttributeCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).NotEmpty().Matches(MasterRules.CodePattern).WithMessage(MasterRules.CodeMessage)
            .MustAsync(async (x, code, ct) => !await db.RoomAttributes.AnyAsync(a => a.Code == code.Trim().ToUpper() && a.Id != x.Id, ct))
            .WithMessage("Another room attribute already uses this code.")
            .OverridePropertyName(nameof(RoomAttributeRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(RoomAttributeRequest.Name));
        RuleFor(x => x.Data.SortOrder).InclusiveBetween(0, 9999).OverridePropertyName(nameof(RoomAttributeRequest.SortOrder));
    }
}

internal sealed class SaveRoomAttributeCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveRoomAttributeCommand, Guid>
{
    public async Task<Guid> Handle(SaveRoomAttributeCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        RoomAttribute attribute;
        if (request.Id is { } id)
        {
            attribute = await db.RoomAttributes.SingleOrDefaultAsync(a => a.Id == id, cancellationToken) ?? throw new NotFoundException("Room attribute", id);
            if (attribute.Version != d.Version) throw new ConflictException("This attribute was changed by someone else. Reload and try again.");
            attribute.Update(d.Code, d.Name, d.SortOrder);
            attribute.SetActive(d.IsActive);
        }
        else
        {
            attribute = new RoomAttribute(currentUser.RequireProperty(), d.Code, d.Name, d.SortOrder);
            db.RoomAttributes.Add(attribute);
        }

        await db.SaveChangesAsync(cancellationToken);
        return attribute.Id;
    }
}
