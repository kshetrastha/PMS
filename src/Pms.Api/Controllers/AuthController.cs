using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pms.Infrastructure.Web;
using Pms.Application.Features.Auth;
using Pms.Contracts.Auth;

namespace Pms.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(ISender sender) : ControllerBase
{
    /// <summary>Sign in. Returns a short-lived access token and a refresh token. Locks the account after 5 failures.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(ApiHardening.LoginLimit)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct) =>
        ToResult(await sender.Send(new LoginCommand(request.UserName, request.Password), ct), "invalid_credentials");

    /// <summary>Exchange a refresh token for a new token pair. The refresh token is single use (rotated).</summary>
    [HttpPost("refresh")]
    [AllowAnonymous] // possession of the refresh token is the credential
    [EnableRateLimiting(ApiHardening.RefreshLimit)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest request, CancellationToken ct) =>
        ToResult(await sender.Send(new RefreshTokenCommand(request.RefreshToken), ct), "invalid_refresh_token");

    /// <summary>Revoke the sign-in the refresh token belongs to. Always 204.</summary>
    [HttpPost("logout")]
    [AllowAnonymous] // works with an expired access token; possession of the refresh token is the credential
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest request, CancellationToken ct)
    {
        await sender.Send(new LogoutCommand(request.RefreshToken), ct);
        return NoContent();
    }

    /// <summary>Change your own password. Ends all your other sessions and returns a fresh token pair.</summary>
    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting(ApiHardening.PasswordLimit)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<TokenResponse> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct) =>
        await sender.Send(new ChangePasswordCommand(request.CurrentPassword, request.NewPassword), ct);

    private IActionResult ToResult(AuthResult result, string errorCode)
    {
        if (result.Succeeded) return Ok(result.Tokens);
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status401Unauthorized, result.Error);
        problem.Extensions["errorCode"] = errorCode;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status401Unauthorized, ContentTypes = { "application/problem+json" } };
    }
}
