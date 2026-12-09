using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Infrastructure;

namespace Orbit.Api.Controllers;

/// <summary>
/// The three routes Telefonchy pushes to. They are the only anonymous endpoints besides sign-in, and that
/// is the provider's fault rather than ours: the call-event body carries the webservice token, but the CDR
/// and IVR bodies carry no secret, no signature and no signed header at all. The random segment in the URL
/// is therefore the only credential these routes can have, which is why it is compared in constant time and
/// why a wrong one answers 403 rather than something informative.
/// </summary>
[ApiController]
[Route("api/integrations/telefonchy/hooks")]
[Produces("application/json")]
public class TelefonchyHooksController(OrbitDbContext db, ITelefonchyIngestor ingestor,
    ILogger<TelefonchyHooksController> log) : ControllerBase
{
    private const long MaxBodyBytes = 64 * 1024;

    /// <summary>The panel field is «Events Hook». Ringing and hangup both land here.</summary>
    [HttpPost("event/{secret}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(TelefonchyIngestResultDto), StatusCodes.Status200OK)]
    public Task<IActionResult> CallEvent(string secret, CancellationToken ct)
        => ReceiveAsync(secret, TelefonchyEventKind.CallEvent, ct, checkBodyToken: true);

    /// <summary>Call detail records: the finished call with its durations and audio id.</summary>
    [HttpPost("cdr/{secret}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(TelefonchyIngestResultDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Cdr(string secret, CancellationToken ct)
        => ReceiveAsync(secret, TelefonchyEventKind.Cdr, ct, checkBodyToken: false);

    /// <summary>
    /// Digits pressed in the voice menu. The provider requires a 2xx inside two seconds, so this answers
    /// 204 and never does anything slow.
    /// </summary>
    [HttpPost("ivr/{secret}")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Ivr(string secret, CancellationToken ct)
    {
        var outcome = await ReceiveAsync(secret, TelefonchyEventKind.IvrInput, ct, checkBodyToken: false);

        // Store the digits when they are usable, but let a broken configuration show as a failed delivery.
        return outcome is OkObjectResult ? NoContent() : outcome;
    }

    private async Task<IActionResult> ReceiveAsync(string secret, TelefonchyEventKind kind, CancellationToken ct,
        bool checkBodyToken)
    {
        var settings = await db.TelefonchySettings.FirstOrDefaultAsync(s => s.Id == 1, ct);

        // Nothing was ever configured, or the integration is switched off: the URL does not exist.
        if (settings is null || !settings.Enabled) return NotFound(new { message = "وب‌هوک فعال نیست." });

        if (!SecretMatches(secret, settings.WebhookSecret))
        {
            log.LogWarning("Telefonchy {Kind} webhook rejected from {Ip}: unknown secret", kind, Ip());
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "کلید وب‌هوک معتبر نیست." });
        }

        if (Request.ContentLength is > MaxBodyBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { message = "بدنه وب‌هوک بیش از حد بزرگ است." });

        string payload;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            payload = await reader.ReadToEndAsync(ct);

        // The event route does send the token, so use it as a second check when it is present.
        if (checkBodyToken && !string.IsNullOrWhiteSpace(settings.Token) && !BodyTokenMatches(payload, settings.Token))
        {
            log.LogWarning("Telefonchy event webhook rejected from {Ip}: body token mismatch", Ip());
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "توکن وب‌هوک معتبر نیست." });
        }

        var result = await ingestor.IngestAsync(kind, payload, Ip(), ct);
        log.LogInformation("Telefonchy {Kind} from {Ip}: {State} {Cuid}", kind, Ip(), result.State, result.Cuid);

        return Ok(result);
    }

    private static bool SecretMatches(string? provided, string? stored)
    {
        if (string.IsNullOrEmpty(stored) || provided is null) return false;

        var expected = Encoding.UTF8.GetBytes(stored);
        var actual = Encoding.UTF8.GetBytes(provided);
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private bool BodyTokenMatches(string payload, string token)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("webservice_token", out var node))
            {
                // A body without the field is the older shape; the URL secret already gated the request.
                return true;
            }

            return SecretMatches(node.ValueKind == JsonValueKind.String ? node.GetString() : node.GetRawText(),
                token);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private string? Ip()
        => HttpContext.Connection.RemoteIpAddress?.ToString() ?? HttpContext.Request.Headers["X-Forwarded-For"]
            .FirstOrDefault();
}
