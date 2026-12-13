using System.Net;
using System.Text;
using System.Text.Json;
using Orbit.Application.Common;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Messaging;

/// <summary>Where to reach sms.ir and with which key. Read from the settings row on every call.</summary>
public sealed record SmsIrCredentials(string BaseUrl, string ApiKey, string LineNumber, TimeSpan Timeout)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// A pack the provider accepted. <see cref="MessageIds"/> is aligned with the mobiles that were sent: a
/// <c>null</c> entry means that number was rejected (invalid, or the text was too long for it) and a <c>0</c>
/// means the number sits on the national blacklist. Both arrive inside an otherwise successful call, which is
/// why a receipt has to be read per recipient rather than per request.
/// </summary>
public sealed record SmsBulkReceipt(string? PackId, IReadOnlyList<long?> MessageIds, decimal? Cost);

/// <summary>What <c>GET /v1/send/{messageId}</c> knows about one delivered-or-not message.</summary>
public sealed record SmsMessageStatus(long MessageId, string? Mobile, int? DeliveryState,
    DateTime? DeliveredAtUtc, decimal? Cost, DateTime? SendDateTimeUtc, string? LineNumber);

/// <summary>The refund a cancelled pack produced.</summary>
public sealed record SmsPackDeletion(int ReturnedCreditCount, int SmsCount);

/// <summary>
/// A provider answer that was not success. sms.ir reports nearly everything as HTTP 200 with a status code in
/// the body, so the code — not the transport — decides what happened, and it is kept verbatim because the
/// number is what an operator reads in the help page.
/// </summary>
public sealed class SmsIrApiException : Exception
{
    public SmsIrApiException(int status, string? message, bool transportLost = false)
        : base(Describe(status, message))
    {
        Status = status;
        TransportLost = transportLost;
    }

    public int Status { get; }

    /// <summary>
    /// The request may have reached sms.ir and the answer did not come back. Retrying one of these can send
    /// the same SMS twice, and the service offers no idempotency key to prevent it.
    /// </summary>
    public bool TransportLost { get; }

    /// <summary>Only a key problem is worth telling the operator to re-check their settings for.</summary>
    public bool IsCredentialProblem => Status is 10 or 11 or 12 or 13 or 14;

    /// <summary>Something the account must fix — credit, plan, line activation — not a bad request.</summary>
    public bool IsAccountBlocked => Status is 13 or 14 or 102 or 119 or 123;

    public bool IsRateLimited => Status == 20;

    private static string Describe(int status, string? message)
    {
        var reason = Reason(status);
        var text = string.IsNullOrWhiteSpace(message) ? reason : $"{message.Trim()} ({reason})";
        return string.IsNullOrWhiteSpace(text) ? $"پاسخ ناموفق از پیامک ({status})." : text;
    }

    /// <summary>The provider's own code table, in the wording its documentation uses.</summary>
    public static string? Reason(int status) => status switch
    {
        0 => "خطای سیستمی",
        10 => "کلید API نامعتبر است",
        11 => "کلید API غیرفعال است",
        12 => "درخواست از آی‌پی مجاز انجام نشده",
        13 => "حساب کاربری غیرفعال است",
        14 => "حساب کاربری معلق شده",
        20 => "تعداد درخواست‌ها بیش از سقف مجاز است",
        101 => "شماره خط نامعتبر است",
        102 => "اعتبار حساب کافی نیست",
        103 => "متن پیام خالی است",
        104 => "شماره مقصد نامعتبر است",
        105 or 106 => "تعداد شماره‌ها بیش از سقف مجاز است",
        107 or 108 => "لیست شماره‌ها خالی است",
        109 => "زمان ارسال نامعتبر است",
        110 => "تعداد متن و شماره‌ها برابر نیست",
        111 => "شناسه پیام پیدا نشد",
        112 => "چیزی برای حذف وجود ندارد",
        113 => "قالب پیدا نشد",
        114 => "طول پارامتر قالب بیش از سقف مجاز است",
        115 => "شماره در لیست سیاه است",
        116 => "نام پارامتر خالی است",
        117 => "متن پیام تایید نشده است",
        118 => "تعداد پیام‌های ارسالیشده بیش از حد مجاز است",
        119 => "سقف طرح کاربری پر شده است",
        123 => "خط هنوز فعال نشده است",
        _ => null
    };
}

/// <summary>
/// The single place that speaks HTTP to sms.ir. The envelope is uniform across routes — <c>status</c>,
/// <c>message</c>, <c>data</c> — so it is unwrapped once here and nothing upstream sees it.
/// </summary>
public interface ISmsIrGateway
{
    /// <summary>Lines the key owns. Doubles as the connection test: it proves the key without spending credit.</summary>
    Task<IReadOnlyList<string>> GetLinesAsync(SmsIrCredentials cred, CancellationToken ct);

    /// <summary>
    /// <c>POST /v1/send/bulk</c> on the dedicated line: one text, up to a hundred numbers, one pack.
    /// Times are unix UTC, and a scheduled send has to land between one hour and one year ahead.
    /// </summary>
    Task<SmsBulkReceipt> SendBulkAsync(SmsIrCredentials cred, string messageText, IReadOnlyList<string> mobiles,
        DateTime? sendAtUtc, CancellationToken ct);

    /// <summary>The only delivery feedback sms.ir gives: a pull, never a push.</summary>
    Task<SmsMessageStatus?> GetMessageStatusAsync(SmsIrCredentials cred, long messageId, CancellationToken ct);

    /// <summary>Takes a scheduled pack back off the provider queue and returns what it cost.</summary>
    Task<SmsPackDeletion> DeletePackAsync(SmsIrCredentials cred, string packId, CancellationToken ct);
}

public class SmsIrGateway(IHttpClientFactory httpFactory) : ISmsIrGateway
{
    public const string HttpClientName = "smsir";
    public const string ApiKeyHeader = "X-API-KEY";

    private static readonly JsonSerializerOptions JsonBody = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<string>> GetLinesAsync(SmsIrCredentials cred, CancellationToken ct)
    {
        var data = await SendAsync(cred, HttpMethod.Get, "/v1/line", null, ct);
        if (data.ValueKind != JsonValueKind.Array) return [];

        return data.EnumerateArray()
            .Select(JsonRead.AsString)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .ToList();
    }

    public async Task<SmsBulkReceipt> SendBulkAsync(SmsIrCredentials cred, string messageText,
        IReadOnlyList<string> mobiles, DateTime? sendAtUtc, CancellationToken ct)
    {
        if (mobiles.Count == 0) throw new DomainRuleException("گیرنده‌ای برای ارسال مشخص نشده است.");
        if (string.IsNullOrWhiteSpace(messageText)) throw new DomainRuleException("متن پیام خالی است.");
        if (string.IsNullOrWhiteSpace(cred.LineNumber))
            throw new DomainRuleException("شماره خط پیامک در تنظیمات وارد نشده است.");
        if (mobiles.Count > MessagingSettings.SmsRecipientsPerPack)
            throw new DomainRuleException(
                $"هر درخواست پیامک حداکثر می‌تواند {MessagingSettings.SmsRecipientsPerPack} شماره داشته باشد.");

        var body = new Dictionary<string, object?>
        {
            ["lineNumber"] = long.TryParse(cred.LineNumber, out var line) ? line : cred.LineNumber,
            ["messageText"] = messageText,
            ["mobiles"] = mobiles
        };

        if (sendAtUtc is { } sendAt && sendAt > DateTime.UtcNow)
            body["sendDateTime"] = MessageText.ToUnix(sendAt);

        var data = await SendAsync(cred, HttpMethod.Post, "/v1/send/bulk", body, ct);

        var packId = JsonRead.String(data, "packId");
        var ids = new List<long?>();

        if (JsonRead.Child(data, "messageIds") is { ValueKind: JsonValueKind.Array } array)
            foreach (var item in array.EnumerateArray())
                ids.Add(JsonRead.AsLong(item));

        return new SmsBulkReceipt(packId, ids, JsonRead.Decimal(data, "cost"));
    }

    public async Task<SmsMessageStatus?> GetMessageStatusAsync(SmsIrCredentials cred, long messageId,
        CancellationToken ct)
    {
        try
        {
            var data = await SendAsync(cred, HttpMethod.Get, $"/v1/send/{messageId}", null, ct);
            if (data.ValueKind != JsonValueKind.Object) return null;

            return new SmsMessageStatus(
                JsonRead.Long(data, "messageId") ?? messageId,
                JsonRead.String(data, "mobile"),
                JsonRead.Int(data, "deliveryState"),
                MessageText.FromUnixFlexible(JsonRead.Long(data, "deliveryDateTime")),
                JsonRead.Decimal(data, "cost"),
                MessageText.FromUnixFlexible(JsonRead.Long(data, "sendDateTime")),
                JsonRead.String(data, "lineNumber"));
        }
        catch (SmsIrApiException ex) when (ex.Status == 111)
        {
            // The provider has no record of this message at all. That is an answer, not a failure.
            return null;
        }
    }

    public async Task<SmsPackDeletion> DeletePackAsync(SmsIrCredentials cred, string packId, CancellationToken ct)
    {
        var data = await SendAsync(cred, HttpMethod.Delete,
            $"/v1/send/scheduled/{Uri.EscapeDataString(packId)}", null, ct);

        return new SmsPackDeletion(JsonRead.Int(data, "returnedCreditCount") ?? 0,
            JsonRead.Int(data, "smsCount") ?? 0);
    }

    private async Task<JsonElement> SendAsync(SmsIrCredentials cred, HttpMethod method, string path, object? body,
        CancellationToken ct)
    {
        if (!cred.IsConfigured)
            throw new DomainRuleException("کلید API پیامک تنظیم نشده است.");

        var client = httpFactory.CreateClient(HttpClientName);

        using var request = new HttpRequestMessage(method, BuildUrl(cred.BaseUrl, path));
        request.Headers.TryAddWithoutValidation(ApiKeyHeader, cred.ApiKey);
        request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonBody), Encoding.UTF8,
                "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(cred.Timeout);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The request may already have been read by sms.ir. Whether a retry is safe is the caller's
            // decision, so the distinction is carried on the exception rather than flattened away here.
            throw new SmsIrApiException(0,
                $"پاسخ از پیامک در {cred.Timeout.TotalSeconds:0} ثانیه نرسید.", transportLost: true);
        }
        catch (HttpRequestException ex)
        {
            throw new SmsIrApiException(0, $"ارتباط با سرور پیامک برقرار نشد: {ex.Message}",
                transportLost: true);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            var status = (int)response.StatusCode;

            if (status == (int)HttpStatusCode.TooManyRequests)
                throw new SmsIrApiException(20, "سقف تعداد درخواست‌های ارسال پیامک پر شده است.");

            if (string.IsNullOrWhiteSpace(text))
            {
                if (!response.IsSuccessStatusCode)
                    throw new SmsIrApiException(status, $"پاسخ بدون محتوا از پیامک ({status}).");
                return default;
            }

            JsonElement root;
            try
            {
                using var document = JsonDocument.Parse(text);
                root = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // A login page or a proxy error instead of JSON. The first line is the only clue worth keeping.
                var peek = text.Trim();
                peek = peek.Length > 300 ? peek[..300] : peek;
                throw new SmsIrApiException(status, response.IsSuccessStatusCode ? peek : null);
            }

            if (root.ValueKind != JsonValueKind.Object)
                throw new SmsIrApiException(status, JsonRead.AsString(root));

            var code = JsonRead.Int(root, "status") ?? status;
            var message = JsonRead.String(root, "message");

            // status 1 is the only success value, and it is what a 200 with a refusal still carries.
            if (code != 1) throw new SmsIrApiException(code, message);

            return JsonRead.Child(root, "data") ?? default;
        }
    }

    private static string BuildUrl(string baseUrl, string path)
    {
        var root = baseUrl.TrimEnd('/');
        var relative = path.TrimStart('/');

        // A caller who already pasted the versioned host must not end up with /v1/v1.
        if (relative.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return relative;
        return $"{root}/{relative}";
    }
}
