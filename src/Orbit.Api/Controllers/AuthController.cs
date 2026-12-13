using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public class AuthController(IAuthService auth, ILogger<AuthController> log) : ControllerBase
{
    /// <summary>
    /// What a client may ask before it has a session: today, whether this deployment is the read-only demo.
    /// </summary>
    [HttpGet("info")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthInfoDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Info(CancellationToken ct) => Ok(await auth.InfoAsync(ct));

    /// <summary>Exchanges credentials for an access token plus a rotating refresh token.</summary>
    /// <remarks>
    /// Allowed through the demo guard: while <c>IS_DEMO</c> is on, any name opens a seat and no password is
    /// checked. The only row it writes is the session itself, which the save guard exempts.
    /// </remarks>
    [HttpPost("login")]
    [AllowAnonymous]
    [DemoWritesAllowed]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var result = await auth.LoginAsync(request, Ip(), ct);
        log.LogInformation("Signed in {User} from {Ip}", request.UserNameOrEmail, Ip());
        return Ok(result);
    }

    /// <summary>Rotates a refresh token. Reuse of an old token ends the whole session family.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [DemoWritesAllowed]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest request, CancellationToken ct)
        => Ok(await auth.RefreshAsync(request.RefreshToken, Ip(), ct));

    /// <summary>Ends a session. A visitor must be able to leave, so the demo guard lets this through too.</summary>
    [HttpPost("logout")]
    [Authorize(Policy = Policies.SignIn)]
    [DemoWritesAllowed]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest request, CancellationToken ct)
    {
        await auth.LogoutAsync(request.RefreshToken, ct);
        return NoContent();
    }

    /// <summary>The signed-in user with the permissions and data scope the client may apply.</summary>
    [HttpGet("me")]
    [Authorize(Policy = Policies.SignIn)]
    [ProducesResponseType(typeof(AuthUserDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken ct)
        => Ok(await auth.MeAsync(UserId(), ct));

    [HttpPost("change-password")]
    [Authorize(Policy = Policies.SignIn)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(UserId(), request, ct);
        return NoContent();
    }

    private Guid UserId()
    {
        var raw = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(raw, out var id) ? id : Guid.Empty;
    }

    private string Ip() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
