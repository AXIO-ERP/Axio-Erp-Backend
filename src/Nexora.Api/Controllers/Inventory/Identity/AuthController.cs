using System.Diagnostics;

using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Identity;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Identity.Commands;
using Nexora.Application.Identity.Queries;

namespace Nexora.Api.Controllers.Identity;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
public sealed class AuthController(ISender sender, RefreshCookie cookie) : ControllerBase
{
    /// <summary>Returns the access token in the body and sets the refresh token as an httpOnly cookie.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("login")]                                   // design 31.1: brute-force protection on login
    [HttpPost("login")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var result = await sender.Send(new LoginCommand(request.Email, request.Password), ct);
        cookie.Write(Response, result.RefreshToken, result.RefreshTokenExpiresAtUtc);
        return Ok(LoginResponse.From(result));
    }

    /// <summary>Redeems the cookie's refresh token for a new access token AND a new cookie (rotation).</summary>
    [AllowAnonymous]
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        try
        {
            var raw = cookie.Read(Request) ?? throw new UnauthorizedException("REFRESH_TOKEN_MISSING", "No session cookie was sent.");
            var result = await sender.Send(new RefreshCommand(raw), ct);
            cookie.Write(Response, result.RefreshToken, result.RefreshTokenExpiresAtUtc);
            return Ok(LoginResponse.From(result));
        }
        catch (UnauthorizedException ex)
        {
            // Answer here instead of letting the exception handler do it: that middleware wipes response headers,
            // and we need the Set-Cookie that deletes the dead cookie to survive.
            cookie.Clear(Response);
            var error = new ApiError(ex.Code, ex.Message, null, Activity.Current?.Id ?? HttpContext.TraceIdentifier);
            return StatusCode(StatusCodes.Status401Unauthorized, ApiResponse.Fail(error));
        }
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await sender.Send(new LogoutCommand(cookie.Read(Request)), ct);
        cookie.Clear(Response);
        return NoContent();
    }

    [Authorize]                                                     // any signed-in user; no permission code needed
    [HttpPost("logout-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        await sender.Send(new LogoutAllCommand(), ct);
        cookie.Clear(Response);
        return NoContent();
    }

    [Authorize]                                                     // any signed-in user; no permission code needed
    [HttpGet("me")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken ct) => Ok(await sender.Send(new GetMeQuery(), ct));

    [Authorize]                                                     // any signed-in user; no permission code needed
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await sender.Send(new ChangePasswordCommand(request.CurrentPassword, request.NewPassword), ct);
        cookie.Clear(Response);                                     // every session ended, including this one: sign in again
        return NoContent();
    }
}