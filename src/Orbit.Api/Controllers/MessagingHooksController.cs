using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

/// <summary>
/// The route Resend posts email delivery events to.
/// </summary>
/// <remarks>
/// Unlike the Telefonchy receivers, this one needs no secret in the URL: Svix signs every delivery with the
/// <c>whsec_</c> key that <c>POST /webhooks</c> returned, and <see cref="IMessagingIngestor"/> verifies that
/// signature over the raw bytes before it reads a single field. Which is also why the body is read here
/// rather than bound — a model binder would re-serialize the JSON and the signature would no longer match.
/// <para>
/// Every rejection answers 200. A receiver that answers 4xx on a bad signature tells an attacker which
/// headers parse, and makes Resend retry a forged delivery forever.
/// </para>
/// </remarks>
[ApiController]
[Route("api/messaging")]
[Produces("application/json")]
public class MessagingHooksController(IMessagingIngestor ingestor, ILogger<MessagingHooksController> log)
    : ControllerBase
{
    private const long MaxBodyBytes = 128 * 1024;

    /// <summary>One signed delivery: <c>email.delivered</c>, <c>email.bounced</c>, <c>email.opened</c>, …</summary>
    [HttpPost("resend/webhook")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(MessageIngestResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (Request.ContentLength is > MaxBodyBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                new { message = "بدنه وب‌هوک بیش از حد بزرگ است." });

        string payload;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            payload = await reader.ReadToEndAsync(ct);

        var envelope = new EmailWebhookEnvelope(payload,
            Header("svix-id"), Header("svix-timestamp"), Header("svix-signature"),
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? Request.Headers["X-Forwarded-For"].FirstOrDefault());

        var result = await ingestor.IngestEmailAsync(envelope, ct);

        if (!result.Accepted) log.LogInformation("وب‌هوک ایمیل رد شد از {Ip}: {Reason}", envelope.RemoteIp, result.Reason);

        return Ok(result);
    }

    private string? Header(string name)
        => Request.Headers.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.ToString()
            : null;
}
