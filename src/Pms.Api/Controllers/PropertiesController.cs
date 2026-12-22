using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Properties;
using Pms.Contracts.Properties;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

[ApiController]
[Route("api/v1/properties")]
public sealed class PropertiesController(ISender sender) : ControllerBase
{
    /// <summary>Properties the caller may work in (send one of these ids as X-Property-Id).</summary>
    [HttpGet]
    [Authorize]
    public Task<IReadOnlyList<PropertySummary>> Accessible(CancellationToken ct) => sender.Send(new GetAccessiblePropertiesQuery(), ct);

    /// <summary>The property selected with X-Property-Id, with its current business date. 400 without the header.</summary>
    [HttpGet("current")]
    [Authorize]
    [ProducesResponseType<CurrentPropertyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public Task<CurrentPropertyResponse> Current(CancellationToken ct) => sender.Send(new GetCurrentPropertyQuery(), ct);

    /// <summary>Settings of the selected property (the id must equal X-Property-Id).</summary>
    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    [ProducesResponseType<PropertyDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public Task<PropertyDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetPropertyQuery(id), ct);

    /// <summary>Update the selected property. The currency is locked once room types exist.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePropertyRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdatePropertyCommand(id, r), ct);
        return NoContent();
    }

    /// <summary>Create another property. Requires property.manage and access to all properties.</summary>
    [HttpPost]
    [HasPermission(Permissions.Admin.PropertyManage)]
    [ProducesResponseType<PropertySummary>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreatePropertyRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreatePropertyCommand(r), ct);
        return Created($"api/v1/properties/{id}", new PropertySummary(id, r.Code.Trim().ToUpperInvariant(), r.Name.Trim()));
    }

    /// <summary>IANA time zones a property may use, ordered by UTC offset (for the property form).</summary>
    [HttpGet("time-zones")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    public Task<IReadOnlyList<TimeZoneOption>> TimeZones(CancellationToken ct) => sender.Send(new GetTimeZonesQuery(), ct);

    /// <summary>ISO 3166-1 alpha-2 countries, ordered by name (for the property form).</summary>
    [HttpGet("countries")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    public Task<IReadOnlyList<CountryOption>> Countries(CancellationToken ct) => sender.Send(new GetCountriesQuery(), ct);

    /// <summary>All active properties (for granting access to users).</summary>
    [HttpGet("all")]
    [HasPermission(Permissions.Admin.UsersManage)]
    public Task<IReadOnlyList<PropertySummary>> All(CancellationToken ct) => sender.Send(new GetAllPropertiesQuery(), ct);
}
