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

/// <summary>The IANA time zones this server can resolve, ordered by UTC offset, for the property form.</summary>
public sealed record GetTimeZonesQuery : IRequest<IReadOnlyList<TimeZoneOption>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

internal sealed class GetTimeZonesQueryHandler : IRequestHandler<GetTimeZonesQuery, IReadOnlyList<TimeZoneOption>>
{
    private static readonly Lazy<IReadOnlyList<TimeZoneOption>> Options = new(() => Pms.Domain.Common.TimeZones.IanaIds
        .Select(id => (Id: id, Offset: Pms.Domain.Common.LocalTime.Zone(id).BaseUtcOffset))
        .OrderBy(z => z.Offset).ThenBy(z => z.Id, StringComparer.Ordinal)
        .Select(z => new TimeZoneOption(z.Id, $"(UTC{(z.Offset < TimeSpan.Zero ? "-" : "+")}{z.Offset.Duration():hh\\:mm}) {z.Id}"))
        .ToList());

    public Task<IReadOnlyList<TimeZoneOption>> Handle(GetTimeZonesQuery request, CancellationToken cancellationToken) => Task.FromResult(Options.Value);
}

/// <summary>ISO 3166-1 alpha-2 countries known to this server, ordered by English name, for the property form.</summary>
public sealed record GetCountriesQuery : IRequest<IReadOnlyList<CountryOption>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

internal sealed class GetCountriesQueryHandler : IRequestHandler<GetCountriesQuery, IReadOnlyList<CountryOption>>
{
    private static readonly Lazy<IReadOnlyList<CountryOption>> Options = new(() => System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.SpecificCultures)
        .Select(c =>
        {
            try { return new System.Globalization.RegionInfo(c.Name); }
            catch (ArgumentException) { return null; }
        })
        .Where(r => r is not null && r.TwoLetterISORegionName.Length == 2 && r.TwoLetterISORegionName.All(char.IsAsciiLetterUpper))
        .DistinctBy(r => r!.TwoLetterISORegionName)
        .Select(r => new CountryOption(r!.TwoLetterISORegionName, r.EnglishName))
        .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        .ToList());

    public Task<IReadOnlyList<CountryOption>> Handle(GetCountriesQuery request, CancellationToken cancellationToken) => Task.FromResult(Options.Value);
}
