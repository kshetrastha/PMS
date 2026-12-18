using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Properties;
using Pms.Contracts.Security;

namespace Pms.Application.Features.Properties;

/// <summary>Properties the caller may work in (drives the property switcher).</summary>
public sealed record GetAccessiblePropertiesQuery : IRequest<IReadOnlyList<PropertySummary>>;

internal sealed class GetAccessiblePropertiesQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IPropertyAccessService access)
    : IRequestHandler<GetAccessiblePropertiesQuery, IReadOnlyList<PropertySummary>>
{
    public async Task<IReadOnlyList<PropertySummary>> Handle(GetAccessiblePropertiesQuery request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated) throw new UnauthorizedAccessException();
        var ids = await access.GetAccessiblePropertyIdsAsync(cancellationToken);
        return await db.Properties.AsNoTracking().Where(p => ids.Contains(p.Id)).OrderBy(p => p.Name)
            .Select(p => new PropertySummary(p.Id, p.Code, p.Name)).ToListAsync(cancellationToken);
    }
}

/// <summary>All active properties, for granting access in the user form.</summary>
public sealed record GetAllPropertiesQuery : IRequest<IReadOnlyList<PropertySummary>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.UsersManage;
}

internal sealed class GetAllPropertiesQueryHandler(IPmsDbContext db) : IRequestHandler<GetAllPropertiesQuery, IReadOnlyList<PropertySummary>>
{
    public async Task<IReadOnlyList<PropertySummary>> Handle(GetAllPropertiesQuery request, CancellationToken cancellationToken) =>
        await db.Properties.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name)
            .Select(p => new PropertySummary(p.Id, p.Code, p.Name)).ToListAsync(cancellationToken);
}

/// <summary>The property selected through X-Property-Id, with its business date.</summary>
public sealed record GetCurrentPropertyQuery : IRequest<CurrentPropertyResponse>;

internal sealed class GetCurrentPropertyQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate)
    : IRequestHandler<GetCurrentPropertyQuery, CurrentPropertyResponse>
{
    public async Task<CurrentPropertyResponse> Handle(GetCurrentPropertyQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.PropertyId ?? throw new PropertyRequiredException();
        var p = await db.Properties.AsNoTracking().Where(x => x.Id == propertyId)
                    .Select(x => new { x.Id, x.Code, x.Name, x.TimeZoneId, x.CurrencyCode }).SingleOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("Property", propertyId);
        var date = await businessDate.GetBusinessDateAsync(propertyId, cancellationToken);
        return new CurrentPropertyResponse(p.Id, p.Code, p.Name, p.TimeZoneId, p.CurrencyCode, date);
    }
}
