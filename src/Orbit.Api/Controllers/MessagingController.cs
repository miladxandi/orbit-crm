using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Application.Common;
using Orbit.Infrastructure.Services;

namespace Orbit.Api.Controllers;

/// <summary>
/// Outbound messaging: the sms.ir and Resend configuration, and the messages themselves.
/// </summary>
/// <remarks>
/// Two permission codes rather than one, because a team is often allowed to read what colleagues sent long
/// before it is allowed to send. The credential fields are write-only in the same way an API key is — a
/// response carries a fingerprint hint, never the secret.
/// </remarks>
[ApiController]
[Route("api/messaging")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class MessagingController(IMessagingService messaging) : ControllerBase
{
    // ---------------------------------------------------------------- configuration

    /// <summary>SMS and email configuration with masked keys, plus the last provider error if there was one.</summary>
    [HttpGet("status")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(MessagingStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await messaging.GetStatusAsync(ct));

    /// <summary>Stores the configuration. A blank key field keeps the stored key rather than clearing it.</summary>
    [HttpPut("settings")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(MessagingStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update([FromBody] UpdateMessagingSettingsRequest request, CancellationToken ct)
        => Ok(await messaging.UpdateAsync(request, ct));

    /// <summary>Checks the sms.ir key and confirms it owns the configured line. Sends nothing.</summary>
    [HttpPost("test/sms")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(MessagingTestResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> TestSms(CancellationToken ct) => Ok(await messaging.TestSmsAsync(ct));

    /// <summary>Checks the Resend key and lists the verified sending domains.</summary>
    [HttpPost("test/email")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(MessagingTestResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> TestEmail(CancellationToken ct) => Ok(await messaging.TestEmailAsync(ct));

    /// <summary>
    /// Registers the Resend receiver and stores the signing secret it mints. The secret exists only in that
    /// one response, so this route is the only way to (re)establish it after the settings row loses it.
    /// </summary>
    [HttpPost("settings/webhook")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(MessagingStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SyncWebhook(CancellationToken ct)
        => Ok(await messaging.SyncEmailWebhookAsync(ct));

    /// <summary>Where the provider is told to post, which is also what has to be reachable from the internet.</summary>
    [HttpGet("webhook-route")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public IActionResult WebhookRoute() => Ok(new { route = MessagingService.WebhookRoute });

    // ---------------------------------------------------------------- compose

    /// <summary>What the composer may offer on this card: which channels work and what is missing.</summary>
    [HttpGet("availability")]
    [RequirePermission(Permissions.MessagesView)]
    [ProducesResponseType(typeof(MessagingAvailabilityDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Availability(CancellationToken ct) => Ok(await messaging.AvailabilityAsync(ct));

    /// <summary>
    /// Recipient count, character count and billed segments before anything is written.
    /// <para>
    /// The one POST in the API that a demo visitor is allowed to make: it computes from the body and touches
    /// neither the database nor a provider, and without it the message composer — a thing worth showing —
    /// could not be opened at all.
    /// </para>
    /// </summary>
    [HttpPost("preview")]
    [RequirePermission(Permissions.MessagesView)]
    [DemoWritesAllowed]
    [ProducesResponseType(typeof(MessagePreviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview([FromBody] SendMessageRequest request, CancellationToken ct)
        => Ok(await messaging.PreviewAsync(request, ct));

    /// <summary>One message to one record or one address.</summary>
    [HttpPost("send")]
    [RequirePermission(Permissions.MessagesSend)]
    [ProducesResponseType(typeof(SendMessageResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Send([FromBody] SendMessageRequest request, CancellationToken ct)
        => Ok(await messaging.SendAsync(request, ct));

    /// <summary>
    /// One message to many records. Every recipient still gets its own row, so a campaign shows exactly who
    /// was never reached rather than reporting a single aggregate result.
    /// </summary>
    [HttpPost("send/bulk")]
    [RequirePermission(Permissions.MessagesSend)]
    [ProducesResponseType(typeof(SendMessageResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SendBulk([FromBody] SendBulkMessageRequest request, CancellationToken ct)
        => Ok(await messaging.SendBulkAsync(request, ct));

    // ---------------------------------------------------------------- history

    /// <summary>Paged history, filterable by card, channel, state and batch.</summary>
    [HttpGet]
    [RequirePermission(Permissions.MessagesView)]
    [ProducesResponseType(typeof(PagedResult<OutboundMessageDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] MessageFilters filters, CancellationToken ct)
        => Ok(await messaging.ListAsync(filters, ct));

    /// <summary>The same filter as the list, reduced to the counters the tabs show.</summary>
    [HttpGet("counters")]
    [RequirePermission(Permissions.MessagesView)]
    [ProducesResponseType(typeof(MessageCountersDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Counters([FromQuery] MessageFilters filters, CancellationToken ct)
        => Ok(await messaging.CountersAsync(filters, ct));

    /// <summary>One message with its full delivery log — every provider report, in order.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.MessagesView)]
    [ProducesResponseType(typeof(OutboundMessageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await messaging.GetAsync(id, ct));

    /// <summary>
    /// Asks the provider again now instead of waiting for the next worker pass. SMS only; a Resend email has
    /// no status endpoint, so for one this only re-reads what the webhook already delivered.
    /// </summary>
    [HttpPost("{id:guid}/refresh")]
    [RequirePermission(Permissions.MessagesView)]
    [ProducesResponseType(typeof(OutboundMessageDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(Guid id, CancellationToken ct)
        => Ok(await messaging.RefreshStatusAsync(id, ct));

    /// <summary>
    /// Withdraws a send that has not gone out. An SMS pack still queued at the operator is deleted and the
    /// credit returns; an email already handed to Resend cannot be recalled, and says so.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(Permissions.MessagesSend)]
    [ProducesResponseType(typeof(OutboundMessageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) => Ok(await messaging.CancelAsync(id, ct));
}
