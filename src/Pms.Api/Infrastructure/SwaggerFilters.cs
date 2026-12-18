using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Pms.Contracts.Common;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Pms.Api.Infrastructure;

/// <summary>Adds the optional X-Property-Id header to every authenticated operation in Swagger.</summary>
public sealed class PropertyHeaderOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var anonymous = context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any();
        if (anonymous) return;
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = PmsHeaders.PropertyId,
            In = ParameterLocation.Header,
            Required = false,
            Description = "Selected property id (from GET /api/v1/properties). Required by property-scoped operations.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
        });
    }
}
