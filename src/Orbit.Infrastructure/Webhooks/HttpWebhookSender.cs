using System.Text;
using Microsoft.Extensions.Logging;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>One POST the dispatcher wants delivered.</summary>
public sealed record WebhookRequest(Guid DeliveryId, string Url, string Payload, string EventName, string DedupKey,
    string Secret);

/// <summary>
/// Outcome of one attempt. <see cref="WebhookSendResult.StatusCode"/> is null when the receiver never answered
/// at all, which is a different line in the delivery log from an honest 500.
/// </summary>
public sealed record WebhookSendResult(bool Delivered, int? StatusCode, string? Error)
{
    public static WebhookSendResult Ok(int statusCode) => new(true, statusCode, null);
    public static WebhookSendResult Fail(int? statusCode, string error) => new(false, statusCode, error);
}

/// <summary>
/// The seam the tests use: delivery rules live in <see cref="WebhookDispatch"/> and are provable without a
/// listening port.
/// </summary>
public interface IWebhookSender
{
    Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken ct = default);
}

/// <summary>
/// Posts the queued JSON as-is. The signature covers the exact bytes written to the socket, so the body is
/// encoded once and handed to both the HMAC and the content.
/// </summary>
public sealed class HttpWebhookSender(IHttpClientFactory http, ILogger<HttpWebhookSender> logger) : IWebhookSender
{
    public const string HttpClientName = "orbit-webhook";

    /// <summary>A receiver that does not answer inside this window counts as a failed attempt, not a hung worker.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken ct = default)
    {
        var body = Encoding.UTF8.GetBytes(request.Payload);

        using var message = new HttpRequestMessage(HttpMethod.Post, request.Url)
        {
            Content = new ByteArrayContent(body)
        };
        message.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=utf-8");
        message.Headers.TryAddWithoutValidation("User-Agent", "Orbit-CRM-Webhooks/1.0");
        message.Headers.TryAddWithoutValidation("X-Orbit-Event", request.EventName);
        message.Headers.TryAddWithoutValidation("X-Orbit-Delivery", request.DeliveryId.ToString());
        message.Headers.TryAddWithoutValidation("X-Orbit-Dedup", request.DedupKey);
        message.Headers.TryAddWithoutValidation("X-Orbit-Signature", WebhookSigner.Compute(request.Secret, body));

        using var timeout = new CancellationTokenSource(Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        try
        {
            var client = http.CreateClient(HttpClientName);
            // HeadersRead: the queue never needs the receiver's page, and an oversized echo must not stall it.
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            return response.IsSuccessStatusCode
                ? WebhookSendResult.Ok((int)response.StatusCode)
                : WebhookSendResult.Fail((int)response.StatusCode, $"پاسخ {(int)response.StatusCode} از گیرنده.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("ارسال وب‌هوک به {Url} زمان‌اش گذشت.", request.Url);
            return WebhookSendResult.Fail(null, $"زمان پاسخ {Timeout.TotalSeconds:0} ثانیه‌ای تمام شد.");
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "ارسال وب‌هوک به {Url} نشد.", request.Url);
            return WebhookSendResult.Fail(null, ex is HttpRequestException hre
                ? hre.Message
                : ex.GetType().Name);
        }
    }
}
