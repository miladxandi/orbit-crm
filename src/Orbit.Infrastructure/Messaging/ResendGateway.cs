using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orbit.Application.Common;
using Orbit.Domain;

namespace Orbit.Infrastructure.Messaging;

/// <summary>Where to reach Resend and with which key. Read from the settings row on every call.</summary>
public sealed record ResendCredentials(string BaseUrl, string ApiKey, string From, string? ReplyTo,
    TimeSpan Timeout)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Without a sender there is nothing to address the message from, and Resend refuses.</summary>
    public bool CanSend => IsConfigured && !string.IsNullOrWhiteSpace(From);
}

/// <summary>A message the provider queued. The id is what every later webhook event keys on.</summary>
public sealed record ResendSendReceipt(string Id);

/// <summary>
/// A webhook registration. <see cref="SigningSecret"/> is handed back exactly once, at creation, and is the
/// only thing that makes the receiving endpoint verifiable.
/// </summary>
public sealed record ResendWebhookReceipt(string Id, string? SigningSecret, string? Url);

/// <summary>
/// Resend answers a failure with <c>{name, message}</c> and a real HTTP status, which is the opposite of
/// sms.ir. The name is kept because it is stable and documented (<c>missing_id</c>, <c>invalid_email_address</c>,
/// <c>domain_not_verified</c>, …) while the message is prose.
/// </summary>
public sealed class ResendApiException : Exception
{
    public ResendApiException(int statusCode, string? name, string? message, bool transportLost = false)
        : base(BuildMessage(statusCode, name, message))
    {
        StatusCode = statusCode;
        Name = name;
        TransportLost = transportLost;
    }

    public int StatusCode { get; }
    public string? Name { get; }

    /// <summary>The request may have reached Resend; its idempotency header makes a retry harmless.</summary>
    public bool TransportLost { get; }

    public bool IsRateLimited => StatusCode == (int)HttpStatusCode.TooManyRequests;
    public bool IsUnauthorized => StatusCode is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden;

    /// <summary>Resend is explicit about which addresses are bad, so it is safe to mark those rows failed.</summary>
    public bool IsRecipientProblem =>
        StatusCode == (int)HttpStatusCode.UnprocessableEntity ||
        Name is "invalid_email_address" or "no_receiver_found";

    private static string BuildMessage(int statusCode, string? name, string? message)
    {
        if (!string.IsNullOrWhiteSpace(message)) return message.Trim();
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return $"پاسخ ناموفق از ایمیل ({statusCode}).";
    }
}

/// <summary>The events Orbit subscribes to. Everything else Resend can push is noise for a CRM card.</summary>
public static class ResendEvents
{
    public const string Sent = "email.sent";
    public const string Delivered = "email.delivered";
    public const string DeliveryDelayed = "email.delivery_delayed";
    public const string Bounced = "email.bounced";
    public const string Complained = "email.complained";
    public const string Failed = "email.failed";
    public const string Opened = "email.opened";
    public const string Clicked = "email.clicked";

    public static readonly string[] Subscribed =
    [
        Sent, Delivered, DeliveryDelayed, Bounced, Complained, Failed, Opened, Clicked
    ];

    /// <summary>
    /// The push has no polling counterpart, so a name here is the only status an email ever gets. Unknown
    /// names still land as an event row — a provider that adds a state should not silently drop it.
    /// </summary>
    public static MessageState ToState(string? name) => name switch
    {
        Delivered => MessageState.Delivered,
        Opened => MessageState.Opened,
        Clicked => MessageState.Opened,
        Sent => MessageState.Submitted,
        DeliveryDelayed => MessageState.Pending,
        Scheduled => MessageState.Scheduled,
        Bounced => MessageState.Undeliverable,
        Complained => MessageState.Undeliverable,
        Suppressed => MessageState.Undeliverable,
        Failed => MessageState.Failed,
        _ => MessageState.Submitted
    };

    public const string Scheduled = "email.scheduled";
    public const string Suppressed = "email.suppressed";

    /// <summary>Persian one-liner for the delivery log on the card.</summary>
    public static string Label(string? name) => name switch
    {
        Sent => "ارسال به سرور مقصد",
        Delivered => "تحویل به صندوق مخاطب",
        DeliveryDelayed => "تحویل با تأخیر ادامه دارد",
        Bounced => "برگشت خورد (bounce)",
        Complained => "اسپم گزارش شد",
        Failed => "ارسال شکست خورد",
        Opened => "پیام باز شد",
        Clicked => "روی لینک کلیک شد",
        Scheduled => "زمان‌بندی شد",
        Suppressed => "به‌دلیل فهرست سرکوب ارسال نشد",
        _ => name ?? "رویداد ایمیل"
    };
}

/// <summary>
/// The single place that speaks HTTP to Resend, plus the only place that knows how a Svix signature is
/// built. Verification lives here so the webhook controller can stay a controller.
/// </summary>
public interface IResendGateway
{
    /// <summary>
    /// <c>POST /emails</c>. The idempotency key is what lets the dispatch worker retry a send whose response
    /// never arrived without delivering the same email twice.
    /// </summary>
    Task<ResendSendReceipt> SendAsync(ResendCredentials cred, string[] to, string subject, string? text,
        string? html, string? idempotencyKey, CancellationToken ct);

    /// <summary>Verified domains, used by the connection test to explain why a sender would be refused.</summary>
    Task<IReadOnlyList<string>> GetDomainsAsync(ResendCredentials cred, CancellationToken ct);

    /// <summary><c>POST /webhooks</c>: registers the receiver and returns the secret it mints.</summary>
    Task<ResendWebhookReceipt> CreateWebhookAsync(ResendCredentials cred, string url, string[] events,
        string name, CancellationToken ct);

    Task<IReadOnlyList<ResendWebhookReceipt>> ListWebhooksAsync(ResendCredentials cred, CancellationToken ct);
    Task DeleteWebhookAsync(ResendCredentials cred, string id, CancellationToken ct);

    /// <summary>
    /// Checks the Svix headers over the raw body. Returns null when the payload did not come from Resend,
    /// which the caller must answer exactly as it answers a duplicate.
    /// </summary>
    bool VerifyWebhook(string signingSecret, string? svixId, string? svixTimestamp, string? svixSignature,
        string rawBody, TimeSpan tolerance);
}

public class ResendGateway(IHttpClientFactory httpFactory) : IResendGateway
{
    public const string HttpClientName = "resend";

    /// <summary>Svix tolerance. A push older than this has been replayed, not delivered.</summary>
    public static readonly TimeSpan SignatureTolerance = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonBody = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<ResendSendReceipt> SendAsync(ResendCredentials cred, string[] to, string subject,
        string? text, string? html, string? idempotencyKey, CancellationToken ct)
    {
        if (!cred.CanSend)
            throw new DomainRuleException("کلید API یا آدرس فرستنده ایمیل در تنظیمات وارد نشده است.");
        if (to.Length == 0) throw new DomainRuleException("گیرنده‌ای برای ارسال مشخص نشده است.");
        if (to.Length > 50) throw new DomainRuleException("هر ایمیل حداکثر می‌تواند ۵۰ گیرنده داشته باشد.");

        var body = new Dictionary<string, object?>
        {
            ["from"] = cred.From,
            ["to"] = to,
            ["subject"] = string.IsNullOrWhiteSpace(subject) ? "(بدون موضوع)" : subject
        };

        // Both parts are sent when there is a text body: a client that cannot render HTML still reads this.
        if (!string.IsNullOrWhiteSpace(text)) body["text"] = text;
        if (!string.IsNullOrWhiteSpace(html)) body["html"] = html;
        if (!string.IsNullOrWhiteSpace(cred.ReplyTo)) body["reply_to"] = cred.ReplyTo;

        using var request = Build(cred, HttpMethod.Post, "/emails", body);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        var data = await SendAsync(cred, request, ct);
        var id = JsonRead.String(data, "id") ?? JsonRead.String(data, "emailId");

        if (string.IsNullOrWhiteSpace(id))
            throw new ResendApiException(0, null, "پاسخ ایمیل بدون شناسه برگشت.");

        return new ResendSendReceipt(id);
    }

    public async Task<IReadOnlyList<string>> GetDomainsAsync(ResendCredentials cred, CancellationToken ct)
    {
        using var request = Build(cred, HttpMethod.Get, "/domains", null);
        var data = await SendAsync(cred, request, ct);

        if (JsonRead.Child(data, "data") is not { ValueKind: JsonValueKind.Array } items) return [];

        return items.EnumerateArray()
            .Select(d => JsonRead.String(d, "name"))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .ToList();
    }

    public async Task<ResendWebhookReceipt> CreateWebhookAsync(ResendCredentials cred, string url,
        string[] events, string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new DomainRuleException("نشانی وب‌هوک ایمیل مشخص نشده است.");

        var body = new Dictionary<string, object?>
        {
            ["url"] = url,
            ["events"] = events,
            ["name"] = name
        };

        using var request = Build(cred, HttpMethod.Post, "/webhooks", body);
        var data = await SendAsync(cred, request, ct);

        return new ResendWebhookReceipt(
            JsonRead.String(data, "id") ?? string.Empty,
            JsonRead.String(data, "signing_secret"),
            JsonRead.String(data, "url") ?? url);
    }

    public async Task<IReadOnlyList<ResendWebhookReceipt>> ListWebhooksAsync(ResendCredentials cred,
        CancellationToken ct)
    {
        using var request = Build(cred, HttpMethod.Get, "/webhooks", null);
        var data = await SendAsync(cred, request, ct);

        if (JsonRead.Child(data, "data") is not { ValueKind: JsonValueKind.Array } items) return [];

        return items.EnumerateArray()
            .Select(d => new ResendWebhookReceipt(JsonRead.String(d, "id") ?? string.Empty, null,
                JsonRead.String(d, "url")))
            .Where(d => d.Id.Length > 0)
            .ToList();
    }

    public async Task DeleteWebhookAsync(ResendCredentials cred, string id, CancellationToken ct)
    {
        using var request = Build(cred, HttpMethod.Delete, $"/webhooks/{Uri.EscapeDataString(id)}", null);
        await SendAsync(cred, request, ct);
    }

    public bool VerifyWebhook(string signingSecret, string? svixId, string? svixTimestamp,
        string? svixSignature, string rawBody, TimeSpan tolerance)
    {
        if (string.IsNullOrWhiteSpace(signingSecret) || string.IsNullOrWhiteSpace(svixId)
            || string.IsNullOrWhiteSpace(svixTimestamp) || string.IsNullOrWhiteSpace(svixSignature))
            return false;

        // A replayed capture has a valid signature forever, so the timestamp is what limits the window.
        if (long.TryParse(svixTimestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            var then = DateTimeOffset.FromUnixTimeSeconds(seconds);
            if ((DateTimeOffset.UtcNow - then).Duration() > tolerance) return false;
        }
        else
        {
            return false;
        }

        if (!TryKey(signingSecret, out var key)) return false;

        foreach (var part in svixSignature.Split(',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf(':');
            if (separator <= 0) continue;
            if (!part[..separator].Equals("v1", StringComparison.Ordinal)) continue;

            var expected = Convert.ToBase64String(HMACSHA256.HashData(key,
                Encoding.UTF8.GetBytes($"{svixId}.{svixTimestamp}.{rawBody}")));

            // Constant time: a signature check that returns early on the first byte is a timing oracle.
            if (FixedTimeEquals(expected, part[(separator + 1)..].Trim())) return true;
        }

        return false;
    }

    /// <summary>The secret is <c>whsec_</c> followed by base64 of the raw key, not the text itself.</summary>
    private static bool TryKey(string signingSecret, out byte[] key)
    {
        key = [];
        var encoded = signingSecret.StartsWith("whsec_", StringComparison.OrdinalIgnoreCase)
            ? signingSecret["whsec_".Length..]
            : signingSecret;

        if (encoded.Length == 0) return false;

        try
        {
            key = Convert.FromBase64String(encoded);
            return key.Length > 0;
        }
        catch (FormatException)
        {
            // A secret pasted by hand can lose its padding; fall back to the literal bytes.
            key = Encoding.UTF8.GetBytes(encoded);
            return key.Length > 0;
        }
    }

    private static bool FixedTimeEquals(string a, string b)
        => a.Length == b.Length && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private HttpRequestMessage Build(ResendCredentials cred, HttpMethod method, string path, object? body)
    {
        if (!cred.IsConfigured)
            throw new DomainRuleException("کلید API ایمیل در تنظیمات وارد نشده است.");

        var request = new HttpRequestMessage(method,
            $"{cred.BaseUrl.TrimEnd('/')}/{path.TrimStart('/')}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cred.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonBody), Encoding.UTF8,
                "application/json");

        return request;
    }

    private async Task<JsonElement> SendAsync(ResendCredentials cred, HttpRequestMessage request,
        CancellationToken ct)
    {
        var client = httpFactory.CreateClient(HttpClientName);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(cred.Timeout);

        HttpResponseMessage received;
        try
        {
            received = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ResendApiException(0, null,
                $"پاسخ از ایمیل در {cred.Timeout.TotalSeconds:0} ثانیه نرسید.", transportLost: true);
        }
        catch (HttpRequestException ex)
        {
            throw new ResendApiException(0, null, $"ارتباط با سرور ایمیل برقرار نشد: {ex.Message}",
                transportLost: true);
        }

        using var response = received;

        var text = await response.Content.ReadAsStringAsync(ct);
        var status = (int)response.StatusCode;

        JsonElement root = default;
        var parsed = false;
        if (!string.IsNullOrWhiteSpace(text) && text.TrimStart()[0] == '{')
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                root = document.RootElement.Clone();
                parsed = true;
            }
            catch (JsonException)
            {
                parsed = false;
            }
        }

        if (response.IsSuccessStatusCode)
        {
            if (!parsed)
            {
                // A delete answers with nothing at all, which is success rather than a broken body.
                if (string.IsNullOrWhiteSpace(text)) return default;
                throw new ResendApiException(status, null, FirstLine(text));
            }

            return JsonRead.Child(root, "data") ?? root;
        }

        throw new ResendApiException(status,
            parsed ? JsonRead.String(root, "name") : null,
            parsed ? JsonRead.String(root, "message") ?? FirstLine(text) : FirstLine(text));
    }

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length <= 400 ? line : line[..400];
    }
}
