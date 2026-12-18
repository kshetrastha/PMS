using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Auth;
using Pms.Contracts.Auth;

namespace Pms.Api.Controllers;

[ApiController]
[Authorize] // self-service: any authenticated caller, about itself only
[Route("api/v1/me")]
public sealed class MeController(ISender sender) : ControllerBase
{
    /// <summary>The caller: identity, effective permissions and accessible properties.</summary>
    [HttpGet]
    public Task<MeResponse> Get(CancellationToken ct) => sender.Send(new GetMeQuery(), ct);
}
