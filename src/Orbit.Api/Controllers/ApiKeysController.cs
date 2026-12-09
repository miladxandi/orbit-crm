using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Infrastructure.Auth;

namespace Orbit.Api.Controllers;

/// <summary>
/// Machine keys for the open API. Managing them is a settings-level act, and the secret appears in exactly one
/// response: creating a key. Everything afterwards shows only its prefix, so the list can be reopened safely.
/// </summary>
[ApiController]
[Route("api/settings/api-keys")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class ApiKeysController(IApiKeyService keys) : ControllerBase
{
    /// <summary>Every key with its owner, expiry and last use — never the key itself.</summary>
    [HttpGet]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(IReadOnlyList<ApiKeyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await keys.ListAsync(ct));

    /// <summary>Creates a key for the signed-in user. The raw value in the response is shown once and not stored.</summary>
    [HttpPost]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(CreatedApiKeyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Create([FromBody] CreateApiKeyRequest request, CancellationToken ct)
        => Ok(await keys.CreateAsync(request, CallerIp(), ct));

    /// <summary>Retires a key. It stops working on the next request, not when its cache entry ages out.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        await keys.RevokeAsync(id, ct);
        return NoContent();
    }

    // The API runs behind a proxy, so the socket address is usually the proxy itself.
    private string? CallerIp() => HttpContext.Connection.RemoteIpAddress?.ToString()
                                 ?? HttpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
}
