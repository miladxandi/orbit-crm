using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Orbit.Application.Common;

namespace Orbit.Infrastructure.Services;

/// <summary>Where to reach the phone system and with which token. Read from the settings row per call.</summary>
public sealed record TelefonchyCredentials(string BaseUrl, string Token, TimeSpan Timeout)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Token);
}

/// <summary>A file the provider streamed back: call audio or a voicemail message.</summary>
public sealed record TelefonchyFile(Stream Content, string ContentType, string? FileName, long? Length);

/// <summary>Any timing or size figure in this class is measured, never assumed.</summary>
public sealed record TelefonchyProbe(bool Ok, int StatusCode, int LatencyMs, string? Message, string? Error);

/// <summary>
/// The provider answered with something other than success. The message is the provider's own text, kept
/// verbatim because it is the only explanation the operator gets.
/// </summary>
public sealed class TelefonchyApiException : Exception
{
    public TelefonchyApiException(int code, string? status, string? message, TimeSpan? retryAfter = null)
        : base(string.IsNullOrWhiteSpace(message) ? $"پاسخ ناموفق از تلفنچی ({code})." : message.Trim())
    {
        Code = code;
        Status = status;
        RetryAfter = retryAfter;
    }

    public int Code { get; }
    public string? Status { get; }

    /// <summary>Only 429 carries one; the analysis and operator routes document Retry-After.</summary>
    public TimeSpan? RetryAfter { get; }

    public bool IsRateLimited => Code == (int)HttpStatusCode.TooManyRequests;
    public bool IsUnauthorized => Code is 401 or 402;
}

/// <summary>
/// The single place that speaks HTTP to Telefonchy. Header name, envelope handling and binary downloads are
/// the provider's contract; every other service works with parsed JSON so the contract lives once.
/// </summary>
public interface ITelefonchyGateway
{
    /// <summary>GETs a route and returns its <c>data</c> node. Throws when the envelope says otherwise.</summary>
    Task<JsonElement> GetAsync(TelefonchyCredentials cred, string path,
        IReadOnlyList<(string Name, string Value)>? query, CancellationToken ct);

    Task<JsonElement> PostAsync(TelefonchyCredentials cred, string path, object? body, CancellationToken ct);

    /// <summary>GETs a route whose response is the file itself rather than JSON.</summary>
    Task<TelefonchyFile> GetFileAsync(TelefonchyCredentials cred, string path,
        IReadOnlyList<(string Name, string Value)>? query, long maxBytes, CancellationToken ct);

    /// <summary>Measures whether the host answers at all, without needing a token that works.</summary>
    Task<TelefonchyProbe> ProbeAsync(TelefonchyCredentials cred, CancellationToken ct);
}

public class TelefonchyGateway(IHttpClientFactory httpFactory) : ITelefonchyGateway
{
    public const string HttpClientName = "telefonchy";

    /// <summary>The current docs spell this with a hyphen; the legacy samples used an underscore.</summary>
    public const string TokenHeader = "webservice-token";

    private static readonly JsonSerializerOptions JsonBody = new(JsonSerializerDefaults.Web);

    public async Task<JsonElement> GetAsync(TelefonchyCredentials cred, string path,
        IReadOnlyList<(string Name, string Value)>? query, CancellationToken ct)
    {
        using var response = await SendAsync(cred, HttpMethod.Get, path, query, null, ct);
        return await ReadEnvelopeAsync(response, ct);
    }

    public async Task<JsonElement> PostAsync(TelefonchyCredentials cred, string path, object? body,
        CancellationToken ct)
    {
        using var response = await SendAsync(cred, HttpMethod.Post, path, null, body, ct);
        return await ReadEnvelopeAsync(response, ct);
    }

    public async Task<TelefonchyFile> GetFileAsync(TelefonchyCredentials cred, string path,
        IReadOnlyList<(string Name, string Value)>? query, long maxBytes, CancellationToken ct)
    {
        using var response = await SendAsync(cred, HttpMethod.Get, path, query, null, ct, handleErrors: false);

        if (!response.IsSuccessStatusCode)
        {
            // A failed audio route answers with the same JSON envelope as everything else.
            var message = await SafeTextAsync(response, ct);
            throw new TelefonchyApiException((int)response.StatusCode, null,
                FirstLine(message ?? response.ReasonPhrase));
        }

        var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";

        // JSON here means the provider answered an audio route with an error envelope instead of a file.
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            var text = await SafeTextAsync(response, ct);
            var (status, message, code) = PeekEnvelopeFull(text);
            throw new TelefonchyApiException(code ?? (int)response.StatusCode, status,
                FirstLine(message ?? text));
        }

        var declared = response.Content.Headers.ContentLength;
        if (declared is { } size && size > maxBytes)
            throw new DomainRuleException(
                $"حجم فایل صوتی ({size / (1024 * 1024)} مگابایت) از سقف {maxBytes / (1024 * 1024)} مگابایت بیشتر است.");

        var buffer = new MemoryStream();
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            {
                var chunk = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(chunk, ct)) > 0)
                {
                    if (buffer.Length + read > maxBytes)
                        throw new DomainRuleException(
                            $"حجم فایل صوتی از سقف {maxBytes / (1024 * 1024)} مگابایت بیشتر است.");
                    buffer.Write(chunk, 0, read);
                }
            }

            buffer.Position = 0;
            return new TelefonchyFile(buffer, contentType,
                response.Content.Headers.ContentDisposition?.FileNameStar ??
                response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), buffer.Length);
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    public async Task<TelefonchyProbe> ProbeAsync(TelefonchyCredentials cred, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await SendAsync(cred, HttpMethod.Get, "services", null, null, ct,
                handleErrors: false);
            watch.Stop();

            var body = await SafeTextAsync(response, ct);
            var (status, message) = PeekEnvelope(body);

            return new TelefonchyProbe(response.IsSuccessStatusCode && status is null or "Ok",
                (int)response.StatusCode, (int)watch.ElapsedMilliseconds, message,
                response.IsSuccessStatusCode ? null : FirstLine(body));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            watch.Stop();
            return new TelefonchyProbe(false, 0, (int)watch.ElapsedMilliseconds, null, Describe(ex));
        }
    }

    private async Task<HttpResponseMessage> SendAsync(TelefonchyCredentials cred, HttpMethod method, string path,
        IReadOnlyList<(string Name, string Value)>? query, object? body, CancellationToken ct,
        bool handleErrors = true)
    {
        if (!cred.IsConfigured)
            throw new DomainRuleException("توکن یا آدرس وب‌سرویس تلفنچی تنظیم نشده است.");

        var client = httpFactory.CreateClient(HttpClientName);

        using var request = new HttpRequestMessage(method, BuildUrl(cred.BaseUrl, path, query));
        request.Headers.TryAddWithoutValidation(TokenHeader, cred.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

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
            throw new DomainRuleException(
                $"پاسخ از تلفنچی در {cred.Timeout.TotalSeconds:0} ثانیه نرسید؛ اتصال سرور را بررسی کنید.");
        }
        catch (HttpRequestException ex)
        {
            throw new DomainRuleException($"ارتباط با سرور تلفنچی برقرار نشد: {Describe(ex)}");
        }

        if (!handleErrors) return response;

        if (!response.IsSuccessStatusCode)
        {
            var text = await SafeTextAsync(response, ct);
            var (status, message, code) = PeekEnvelopeFull(text);
            var retryAfter = RetryAfterOf(response);
            response.Dispose();

            throw new TelefonchyApiException(code ?? (int)response.StatusCode, status, message, retryAfter);
        }

        return response;
    }

    private static async Task<JsonElement> ReadEnvelopeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return default;

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object) return root.Clone();

        var code = root.TryGetProperty("code", out var c) ? AsInt(c) : null;
        var status = root.TryGetProperty("status", out var s) ? AsString(s) : null;

        // Success is "Ok" plus 200; anything else carries the reason in message.
        if (code is not (null or 200) || (status is not null && !status.Equals("Ok", StringComparison.OrdinalIgnoreCase)))
        {
            var message = root.TryGetProperty("message", out var m) ? AsString(m) : null;
            throw new TelefonchyApiException(code ?? (int)response.StatusCode, status, message);
        }

        return root.TryGetProperty("data", out var data) ? data.Clone() : default;
    }

    private static string BuildUrl(string baseUrl, string path, IReadOnlyList<(string Name, string Value)>? query)
    {
        var root = baseUrl.TrimEnd('/');
        var relative = path.TrimStart('/');
        var url = new StringBuilder(root.Length + relative.Length + 1).Append(root).Append('/')
            .Append(relative);

        if (query is { Count: > 0 })
        {
            url.Append('?');
            for (var i = 0; i < query.Count; i++)
            {
                if (i > 0) url.Append('&');
                url.Append(Uri.EscapeDataString(query[i].Name)).Append('=')
                    .Append(Uri.EscapeDataString(query[i].Value));
            }
        }

        return url.ToString();
    }

    /// <summary>
    /// Used by every route, so a provider that changes a shape shows up here first. An <b>object</b> never
    /// becomes its own JSON text: <c>current/date</c> answers <c>jalali: { full, date:{string,…}, time:{…} }</c>,
    /// and flattening that returned <c>{"full":"1405-09-16 13:25:48",…}</c> straight into the UI card. It resolves
    /// to the scalar the object carries, or to nothing. Arrays stay raw — the IVR ingest reads a digit list as
    /// the text it arrived in (menu codes like <c>03</c> are not the number three).
    /// </summary>
    public static string? AsString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.Object => ObjectScalar(element),
        _ => element.GetRawText()
    };

    private static string? ObjectScalar(JsonElement obj)
    {
        foreach (var key in ScalarKeys)
            if (obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
                && TelefonchyLimits.Real(field.GetString()) is { } value)
                return value;

        return null;
    }

    /// <summary>The field names the provider uses for the printable form of a compound value, most specific first.</summary>
    private static readonly string[] ScalarKeys = ["full", "string", "value", "name", "label", "text"];

    /// <summary>
    /// The provider sends durations both as numbers (calls list) and as strings (single call), and a
    /// missing recording as <c>false</c> rather than null.
    /// </summary>
    public static int? AsInt(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number when element.TryGetInt32(out var i) => i,
        JsonValueKind.Number => (int)Math.Round(element.GetDouble(), MidpointRounding.AwayFromZero),
        JsonValueKind.String when int.TryParse(element.GetString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed) => parsed,
        JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var real) => (int)Math.Round(real, MidpointRounding.AwayFromZero),
        _ => null
    };

    public static long? AsLong(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number when element.TryGetInt64(out var i) => i,
        JsonValueKind.Number => (long)Math.Round(element.GetDouble()),
        JsonValueKind.String when long.TryParse(element.GetString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    public static bool? AsBool(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.GetDouble() != 0,
        JsonValueKind.String => element.GetString() is "1" or "true" or "True" or "yes",
        _ => null
    };

    public static JsonElement? Child(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
           value.ValueKind != JsonValueKind.Null && value.ValueKind != JsonValueKind.Undefined
            ? value
            : null;

    public static string? Text(JsonElement parent, string name)
        => Child(parent, name) is { } child ? AsString(child) : null;

    public static int? Number(JsonElement parent, string name)
        => Child(parent, name) is { } child ? AsInt(child) : null;

    /// <summary>First populated field among <paramref name="names"/>, for routes that renamed a concept.</summary>
    public static string? FirstOf(JsonElement parent, params string[] names)
    {
        foreach (var name in names)
            if (TelefonchyLimits.Real(Text(parent, name)) is { } value)
                return value;

        return null;
    }

    /// <summary>
    /// The same concept is an object with an id on one route and a bare number on another, so both shapes
    /// are read here rather than in every caller.
    /// </summary>
    public static string? IdOf(JsonElement parent, string name, params string[] keys)
    {
        var child = Child(parent, name);
        if (child is null) return null;

        if (child.Value.ValueKind != JsonValueKind.Object) return AsString(child.Value);

        foreach (var key in keys.Length == 0 ? ["id", "number"] : keys)
            if (TelefonchyLimits.Real(Text(child.Value, key)) is { } clean)
                return clean;

        return null;
    }

    /// <summary>Reads <c>parent.container.side.name</c>, where the side may also be a plain string.</summary>
    public static string? NameOf(JsonElement parent, string container, string side)
    {
        if (Child(parent, container) is not { ValueKind: JsonValueKind.Object } outer) return null;
        if (Child(outer, side) is not { } sideNode) return null;

        return sideNode.ValueKind == JsonValueKind.Object ? Text(sideNode, "name") : AsString(sideNode);
    }

    /// <summary>An audio id the provider reports as <c>false</c> means there is no file, not a file named false.</summary>
    public static string? FileIdOf(JsonElement parent, string name)
        => Child(parent, name) is { } child && child.ValueKind != JsonValueKind.False
            ? TelefonchyLimits.Real(AsString(child))
            : null;

    private static (string? Status, string? Message) PeekEnvelope(string? body)
    {
        var (status, message, _) = PeekEnvelopeFull(body);
        return (status, message);
    }

    private static (string? Status, string? Message, int? Code) PeekEnvelopeFull(string? body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.TrimStart()[0] != '{') return (null, null, null);

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return (
                root.TryGetProperty("status", out var s) ? AsString(s) : null,
                root.TryGetProperty("message", out var m) ? AsString(m) : null,
                root.TryGetProperty("code", out var c) ? AsInt(c) : null);
        }
        catch (JsonException)
        {
            return (null, null, null);
        }
    }

    private static async Task<string?> SafeTextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is { } retry)
        {
            if (retry.Delta is { } delta) return delta;
            if (retry.Date is { } date) return date - DateTimeOffset.UtcNow;
        }

        return null;
    }

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length <= 400 ? line : line[..400];
    }

    private static string Describe(Exception ex)
        => ex.InnerException is { } inner && inner is not HttpRequestException
            ? $"{ex.GetType().Name}: {inner.Message}"
            : ex.Message;
}
