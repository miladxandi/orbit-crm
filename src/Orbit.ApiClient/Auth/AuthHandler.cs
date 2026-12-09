using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Orbit.ApiClient.Http;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// Attaches the bearer token, refreshes it once when the API answers 401, and replays the original
/// request. UI pages never see token plumbing: they call <c>ILeadService</c> and get either data or the
/// same exception they would get when the service runs in-process.
/// </summary>
/// <remarks>
/// <see cref="IHttpClientFactory"/> pools the handler chain and may keep this instance far longer than
/// a Blazor circuit, so it holds no per-user state: the token store and the events object travel on each
/// request through <see cref="OrbitRequestKeys"/>, stamped by <c>OrbitHttpClient</c>.
/// </remarks>
public sealed class AuthHandler : DelegatingHandler
{
    /// <summary>Name of the plain client used for the refresh call: no handler chain, so no loop.</summary>
    public const string RefreshClientName = "orbit-refresh";

    /// <summary>
    /// One semaphore per store instance. Ten list pages failing at once must trigger one refresh, not
    /// ten, because rotating a refresh token invalidates the value the other nine are holding.
    /// </summary>
    private static readonly ConditionalWeakTable<ITokenStore, SemaphoreSlim> Gates = new();

    private readonly IHttpClientFactory _http;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly OrbitClientOptions _options;
    private readonly JsonSerializerOptions _json;
    private readonly ILogger<AuthHandler>? _log;

    /// <param name="scopeFactory">
    /// Not <c>IServiceProvider</c>: the factory hands this handler the provider of an internal scope that
    /// it disposes on rotation, and a scoped store resolved from a singleton provider would be the wrong
    /// user's. The session normally travels on the request instead.
    /// </param>
    public AuthHandler(IHttpClientFactory http, IServiceScopeFactory scopeFactory, OrbitClientOptions options,
        JsonSerializerOptions json, ILogger<AuthHandler>? log = null)
    {
        _http = http;
        _scopeFactory = scopeFactory;
        _options = options;
        _json = json;
        _log = log;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken ct)
    {
        // Only a hand-built HttpClient needs the fallback scope; OrbitHttpClient always stamps the request.
        var session = ResolveSession(request);
        if (session is null) return await base.SendAsync(request, ct);

        var (store, events, owned) = session.Value;
        try
        {
            return await SendWithAuthAsync(request, store, events, ct);
        }
        finally
        {
            owned?.Dispose();
        }
    }

    private async Task<HttpResponseMessage> SendWithAuthAsync(HttpRequestMessage request, ITokenStore store,
        AuthEvents? events, CancellationToken ct)
    {
        // A 401 from the auth endpoints themselves means "sign in again", never "refresh".
        var skipRefresh = request.Options.TryGetValue(OrbitRequestKeys.SkipRefresh, out var skip) && skip;
        var tokens = await store.GetAsync(ct);

        if (tokens.HasAccessToken)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        if (skipRefresh) return await base.SendAsync(request, ct);

        // Known-expired token: refresh up front instead of spending a round trip that can only fail.
        if (tokens.HasAccessToken && tokens.HasRefreshToken && IsExpired(tokens.AccessToken))
            tokens = await RefreshOnceAsync(store, events, tokens, ct) ?? tokens;

        var sentAccessToken = tokens.AccessToken;

        // Re-stamp: the header above carried the token from before the refresh.
        if (tokens.HasAccessToken)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var replayable = await PrepareReplayAsync(request);
        var response = await base.SendAsync(request, ct);

        if (response.StatusCode != HttpStatusCode.Unauthorized || !replayable) return response;

        var fresh = await RecoverAsync(store, events, sentAccessToken, ct);
        if (fresh is null) return response;

        response.Dispose();

        using var replay = Clone(request);
        replay.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fresh);
        return await base.SendAsync(replay, ct);
    }

    /// <summary>
    /// One refresh attempt shared by everyone waiting on this store. If a parallel request already
    /// rotated the token while this one queued, its value is returned without a second call.
    /// </summary>
    private async Task<string?> RecoverAsync(ITokenStore store, AuthEvents? events, string? staleAccessToken,
        CancellationToken ct)
    {
        var gate = Gates.GetValue(store, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var tokens = await store.GetAsync(ct);

            if (tokens.HasAccessToken
                && !string.Equals(tokens.AccessToken, staleAccessToken, StringComparison.Ordinal)
                && !IsExpired(tokens.AccessToken))
                return tokens.AccessToken;

            if (!tokens.HasRefreshToken)
            {
                await SignOutAsync(store, events, AuthExpiredReason.MissingRefreshToken, ct);
                return null;
            }

            return (await RefreshOnceAsync(store, events, tokens, ct))?.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<AuthTokens?> RefreshOnceAsync(ITokenStore store, AuthEvents? events, AuthTokens tokens,
        CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url("api/auth/refresh"))
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { RefreshToken = tokens.RefreshToken }, _json),
                    Encoding.UTF8, "application/json")
            };

            using var response = await _http.CreateClient(RefreshClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _log?.LogWarning("Token refresh rejected with {Status}", (int)response.StatusCode);
                await SignOutAsync(store, events, AuthExpiredReason.RefreshRejected, ct);
                return null;
            }

            var payload = await response.Content.ReadFromJsonAsync<LoginResponseDto>(_json, ct);
            if (payload is null || string.IsNullOrEmpty(payload.AccessToken))
            {
                await SignOutAsync(store, events, AuthExpiredReason.RefreshFailed, ct);
                return null;
            }

            var rotated = new AuthTokens(payload.AccessToken, payload.RefreshToken, payload.User,
                payload.AccessTokenExpiresAtUtc == default ? null : payload.AccessTokenExpiresAtUtc);

            await store.SetAsync(rotated, ct);
            if (events is not null) await events.RaiseTokenRefreshedAsync(ct);
            return rotated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "Token refresh failed");
            await SignOutAsync(store, events, AuthExpiredReason.RefreshFailed, ct);
            return null;
        }
    }

    private static async Task SignOutAsync(ITokenStore store, AuthEvents? events, AuthExpiredReason reason,
        CancellationToken ct)
    {
        await store.ClearAsync(ct);
        if (events is not null) await events.RaiseSignedOutAsync(reason, ct);
    }

    /// <summary>
    /// A buffered body can be sent twice; a caller-owned stream cannot. Big uploads therefore keep their
    /// 401 response and simply benefit from the refreshed token when the page retries.
    /// </summary>
    private async Task<bool> PrepareReplayAsync(HttpRequestMessage request)
    {
        if (request.Content is null) return true;

        // Streams are consumed by the first send and cannot be re-read, so never buffer an upload just to
        // be ready for a 401; the page retries it with the refreshed token instead.
        if (request.Content is StreamContent or MultipartFormDataContent) return false;

        try
        {
            // The length is often only known after serialization (JsonContent sets no header), so the limit
            // itself decides: LoadIntoBufferAsync throws IOException once it is exceeded.
            await request.Content.LoadIntoBufferAsync(_options.RetryBufferLimitBytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            _log?.LogDebug(ex, "Request body is not replayable");
            return false;
        }
    }

    private HttpRequestMessage Clone(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri) { Version = original.Version };

        foreach (var (key, value) in original.Options) clone.Options.TryAdd(key, value);
        foreach (var header in original.Headers) clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        if (original.Content is not null)
        {
            // Safe: PrepareReplayAsync buffered the body before the first send.
            var content = new ByteArrayContent(original.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());

            foreach (var header in original.Content.Headers)
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);

            clone.Content = content;
        }

        return clone;
    }

    private bool IsExpired(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken)) return true;

        var expiry = JwtExpiry.TryRead(accessToken);

        // Without a readable exp claim the 401 path is the only way to learn: never pre-emptively fail.
        return expiry is not null && expiry.Value - _options.TokenExpirySkew <= DateTime.UtcNow;
    }

    private string Url(string path)
        => _options.BaseAddress is null ? path : new Uri(_options.BaseAddress, path.TrimStart('/')).ToString();

    private (ITokenStore Store, AuthEvents? Events, IServiceScope? Owned)? ResolveSession(
        HttpRequestMessage request)
    {
        if (request.Options.TryGetValue(OrbitRequestKeys.TokenStore, out var stamped) && stamped is not null)
        {
            request.Options.TryGetValue(OrbitRequestKeys.Events, out var events);
            return (stamped, events, null);
        }

        // A raw HttpClient built by hand: fall back to the session services of a scope of our own.
        var scope = _scopeFactory.CreateScope();
        var store = Get<ITokenStore>(scope.ServiceProvider);

        if (store is null)
        {
            scope.Dispose();
            return null;
        }

        return (store, Get<AuthEvents>(scope.ServiceProvider), scope);
    }

    private T? Get<T>(IServiceProvider services) where T : class
    {
        try
        {
            return services.GetService<T>();
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "{Name} is not resolvable from this provider", typeof(T).Name);
            return null;
        }
    }
}
