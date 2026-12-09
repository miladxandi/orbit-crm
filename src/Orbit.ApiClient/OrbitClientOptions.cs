namespace Orbit.ApiClient;

/// <summary>
/// Everything a host must say about the API it talks to. Kept as plain options so a Blazor Server
/// app, a Blazor WASM app and the MAUI hybrid can all configure it from appsettings or code.
/// </summary>
public sealed class OrbitClientOptions
{
    /// <summary>Root of the API, for example <c>https://localhost:7294/</c>. Required.</summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>
    /// Client hint sent with the login request. "web" keeps a session longer than "maui"/"mobile",
    /// mirroring <see cref="Orbit.Application.Dtos.LoginRequest.Client"/>.
    /// </summary>
    public string ClientName { get; set; } = "web";

    /// <summary>Timeout for ordinary CRM calls. Lists and reports can be slow on a cold database.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Shorter timeout for login and token refresh so a dead server fails fast in the UI.</summary>
    public TimeSpan AuthTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Clock slack accepted before an access token is considered expired. The client refreshes
    /// slightly early so a request in flight does not land on an expired token.
    /// </summary>
    public TimeSpan TokenExpirySkew { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Request bodies up to this size are buffered so they can be replayed after a token refresh.
    /// Larger uploads (attachments) are not replayed; the caller simply retries after signing in.
    /// </summary>
    public long RetryBufferLimitBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>
    /// Fallback used by <c>IMoneyConverter</c> before the first rate table arrives from the server.
    /// </summary>
    public string DefaultCurrencyCode { get; set; } = "IRR";
}
