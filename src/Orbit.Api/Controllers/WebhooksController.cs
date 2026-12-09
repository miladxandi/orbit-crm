using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

/// <summary>
/// Outbound webhooks: the URLs that receive CRM events, what each one subscribed to, and what the queue did
/// about it. The signing secret appears in exactly two responses (create and rotate), the same rule as an API key.
/// </summary>
[ApiController]
[Route("api/settings/webhooks")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class WebhooksController(IWebhookService hooks) : ControllerBase
{
    /// <summary>The events Orbit can push, with the labels the settings screen offers.</summary>
    [HttpGet("events")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(IReadOnlyList<WebhookEventOptionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Events(CancellationToken ct) => Ok(await hooks.CatalogAsync(ct));

    /// <summary>Every configured endpoint with its queue counts — never its secret.</summary>
    [HttpGet]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(IReadOnlyList<WebhookEndpointDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await hooks.ListAsync(ct));

    /// <summary>Adds an endpoint. The returned secret is the only time Orbit gives it out.</summary>
    [HttpPost]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(CreatedWebhookEndpointDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Create([FromBody] UpsertWebhookEndpointRequest request, CancellationToken ct)
        => Ok(await hooks.CreateAsync(request, ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(WebhookEndpointDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpsertWebhookEndpointRequest request,
        CancellationToken ct) => Ok(await hooks.UpdateAsync(id, request, ct));

    /// <summary>New signing key for the same URL, returned once. Anything already queued keeps the old signature.</summary>
    [HttpPost("{id:guid}/rotate")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(CreatedWebhookEndpointDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Rotate(Guid id, CancellationToken ct) => Ok(await hooks.RotateSecretAsync(id, ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await hooks.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Queues a ping and posts it immediately, so the screen can show the real receiver answer.</summary>
    [HttpPost("{id:guid}/test")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(WebhookDeliveryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(Guid id, CancellationToken ct) => Ok(await hooks.TestAsync(id, ct));

    /// <summary>Most recent deliveries for one endpoint, newest first.</summary>
    [HttpGet("{id:guid}/deliveries")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(IReadOnlyList<WebhookDeliveryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Deliveries(Guid id, [FromQuery] int take, CancellationToken ct)
        => Ok(await hooks.DeliveriesAsync(id, take == 0 ? 50 : take, ct));

    /// <summary>Replays a stored body, byte for byte, at the same URL.</summary>
    [HttpPost("deliveries/{deliveryId:guid}/resend")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(WebhookDeliveryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Resend(Guid deliveryId, CancellationToken ct)
        => Ok(await hooks.ResendAsync(deliveryId, ct));
}
