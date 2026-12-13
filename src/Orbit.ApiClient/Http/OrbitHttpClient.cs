using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.ApiClient.Auth;
using Orbit.ApiClient.Http;

namespace Orbit.ApiClient;

/// <summary>
/// The single place where HTTP meets the Orbit contract: builds the URL, serialises the body with the
/// server's JSON settings, stamps the request with the caller's token store and turns a failed answer
/// into the exception type the in-process services would have thrown. Module clients are thin because
/// of this class.
/// </summary>
public sealed class OrbitHttpClient
{
    /// <summary>Name of the typed client registered by <c>AddOrbitApiClient</c>.</summary>
    public const string ClientName = "orbit-api";

    private readonly HttpClient _http;
    private readonly ITokenStore _tokens;
    private readonly AuthEvents _events;
    private readonly OrbitClientOptions _options;
    private readonly ILogger<OrbitHttpClient>? _log;

    public OrbitHttpClient(HttpClient http, ITokenStore tokens, AuthEvents events, OrbitClientOptions options,
        JsonSerializerOptions json, ILogger<OrbitHttpClient>? log = null)
    {
        _http = http;
        _tokens = tokens;
        _events = events;
        _options = options;
        Json = json;
        _log = log;
    }

    /// <summary>The shared serializer: camelCase, enums as names, case-insensitive reading.</summary>
    public JsonSerializerOptions Json { get; }

    /// <summary>The underlying client, for hosts that need a call this layer does not model yet.</summary>
    public HttpClient Http => _http;

    public OrbitClientOptions Options => _options;

    /// <summary>
    /// Relative API URL with the filter object flattened into the query string. It stays relative here and is
    /// resolved by <see cref="Build"/>, so a host that moved to another server is honoured by the next call.
    /// </summary>
    public string Url(string path, object? query = null)
        => QueryBuilder.Append(path.TrimStart('/'), query);

    /// <summary>Relative API URL built from hand-picked values instead of a filter object.</summary>
    public string UrlWith(string path, params (string Name, object? Value)[] values)
        => QueryBuilder.AppendValues(path.TrimStart('/'), values);
    // ---- verbs ----------------------------------------------------------------------------
    // Module clients compose the URL first (Url/UrlWith), so these signatures stay unambiguous.

    public Task<T> GetAsync<T>(string path, CancellationToken ct = default)
        => ReadAsync<T>(HttpMethod.Get, path, null, null, false, ct);

    public Task<T> PostAsync<T>(string path, object? body, CancellationToken ct = default, bool skipRefresh = false)
        => ReadAsync<T>(HttpMethod.Post, path, body, null, skipRefresh, ct);

    public Task<T> PutAsync<T>(string path, object? body, CancellationToken ct = default)
        => ReadAsync<T>(HttpMethod.Put, path, body, null, false, ct);

    public Task PostAsync(string path, object? body = null, CancellationToken ct = default, bool skipRefresh = false)
        => SendVoidAsync(HttpMethod.Post, path, body, null, skipRefresh, ct);

    public Task PutAsync(string path, object? body, CancellationToken ct = default)
        => SendVoidAsync(HttpMethod.Put, path, body, null, false, ct);

    public Task DeleteAsync(string path, CancellationToken ct = default)
        => SendVoidAsync(HttpMethod.Delete, path, null, null, false, ct);

    /// <summary>POSTs a prepared content, for multipart uploads.</summary>
    public Task<T> PostContentAsync<T>(string path, HttpContent content, CancellationToken ct = default)
        => ReadAsync<T>(HttpMethod.Post, path, content, null, false, ct);

    /// <summary>Raw bytes plus the file name the server sent, used by report exports.</summary>
    public async Task<BinaryResponse> GetBinaryAsync(string path, CancellationToken ct = default)
    {
        var response = await SendAsync(HttpMethod.Get, path, null, null, false,
            HttpCompletionOption.ResponseHeadersRead, ct);

        using (response)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return new BinaryResponse(bytes, ContentType(response) ?? "application/octet-stream",
                FileName(response) ?? "download");
        }
    }

    /// <summary>
    /// Opens a stream response. The returned stream owns the underlying response, so the caller must
    /// dispose it; used by attachment download.
    /// </summary>
    public async Task<StreamResponse> OpenStreamAsync(string path, CancellationToken ct = default)
    {
        var response = await SendAsync(HttpMethod.Get, path, null, null, false,
            HttpCompletionOption.ResponseHeadersRead, ct);

        var stream = await response.Content.ReadAsStreamAsync(ct);
        return new StreamResponse(stream, FileName(response), ContentType(response),
            response.Content.Headers.ContentLength);
    }

    // ---- plumbing --------------------------------------------------------------------------

    private async Task<T> ReadAsync<T>(HttpMethod method, string path, object? body, object? query,
        bool skipRefresh, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, body, query, skipRefresh,
            HttpCompletionOption.ResponseContentRead, ct);

        var json = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return Default<T>(response);

        try
        {
            return JsonSerializer.Deserialize<T>(json, Json)
                   ?? throw new ApiException((int)response.StatusCode, "پاسخ خالی است", null,
                       response.RequestMessage?.RequestUri?.ToString());
        }
        catch (JsonException ex)
        {
            // The reader's own sentence names a token and a position — log material, not a toast. The URI is
            // kept on the exception so the log line can still say which call went wrong.
            _log?.LogWarning(ex, "Unreadable JSON from {Uri}", response.RequestMessage?.RequestUri);
            throw new ApiException((int)response.StatusCode, "پاسخ نامعتبر است", null,
                response.RequestMessage?.RequestUri?.ToString());
        }
    }

    private async Task SendVoidAsync(HttpMethod method, string path, object? body, object? query,
        bool skipRefresh, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, body, query, skipRefresh,
            HttpCompletionOption.ResponseContentRead, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body,
        object? query, bool skipRefresh, HttpCompletionOption completion, CancellationToken ct)
    {
        using var request = Build(method, path, body, query, skipRefresh);
        Stamp(request);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, completion, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Somebody ended this call on purpose; that is not a failure worth re-wording.
            throw;
        }
        catch (Exception ex)
        {
            // Nothing ever answered, so there is no server error body to sanitize — what would reach a screen
            // is the framework's own English ("No connection could be made because the target machine actively
            // refused it"), a DNS name or a TLS detail. Words a salesperson cannot act on. The real reason is
            // written to the log with its stack, and the caller gets the one sentence that is true whatever
            // the cause was: the server did not answer.
            _log?.LogWarning(ex, "API request {Method} {Uri} never reached the server", method, request.RequestUri);

            throw new ApiException(0, "ارتباط با سرور برقرار نشد، کمی بعد دوباره امتحان کنید",
                null, request.RequestUri?.ToString());
        }

        if (response.IsSuccessStatusCode) return response;

        using (response)
            throw await ApiErrorMapper.MapAsync(response, Json, ct);
    }

    private HttpRequestMessage Build(HttpMethod method, string path, object? body, object? query,
        bool skipRefresh)
    {
        var request = new HttpRequestMessage(method, Absolute(Url(path, query)));

        switch (body)
        {
            case null:
                break;
            case HttpContent content:
                request.Content = content;
                break;
            default:
                request.Content = JsonContent.Create(body, options: Json);
                break;
        }

        if (skipRefresh) request.Options.Set(OrbitRequestKeys.SkipRefresh, true);
        return request;
    }

    /// <summary>
    /// Resolves the URL against the options rather than letting <see cref="HttpClient"/> do it from its own
    /// BaseAddress. The pooled client keeps whatever address it was created with, so a host that can point
    /// itself at another server while it runs would otherwise keep dialing the old one.
    /// </summary>
    private Uri Absolute(string pathAndQuery)
        => _options.BaseAddress is { } root
            ? new Uri(root, pathAndQuery)
            : new Uri(pathAndQuery, UriKind.Relative);

    /// <summary>
    /// Hands this request the token store of the caller's own DI scope. The handler chain is pooled, so
    /// this is how a Blazor Server circuit keeps its tokens away from the next circuit.
    /// </summary>
    private void Stamp(HttpRequestMessage request)
    {
        request.Options.Set(OrbitRequestKeys.TokenStore, _tokens);
        request.Options.Set(OrbitRequestKeys.Events, _events);
    }

    private static T Default<T>(HttpResponseMessage response)
    {
        // A 204 is a legitimate empty answer for a nullable reference result; anything else is a bug.
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.ResetContent
            && default(T) is null)
            return default!;

        throw new ApiException((int)response.StatusCode, "پاسخ خالی است", null,
            response.RequestMessage?.RequestUri?.ToString());
    }

    private static string? ContentType(HttpResponseMessage response)
        => response.Content.Headers.ContentType?.MediaType;

    private static string? FileName(HttpResponseMessage response)
    {
        var value = response.Content.Headers.ContentDisposition?.FileNameStar
                    ?? response.Content.Headers.ContentDisposition?.FileName;

        return value?.Trim('"');
    }
}

/// <summary>A downloaded file: report exports and attachments.</summary>
public sealed record BinaryResponse(byte[] Content, string ContentType, string FileName);

/// <summary>
/// A streamed download. Disposing <see cref="Content"/> releases the connection, so callers must not
/// also dispose the response they got it from.
/// </summary>
public sealed record StreamResponse(Stream Content, string? FileName, string? ContentType, long? SizeBytes);
