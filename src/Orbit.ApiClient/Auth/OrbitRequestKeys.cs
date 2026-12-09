
namespace Orbit.ApiClient.Auth;

/// <summary>
/// Per-request side channel. A <c>DelegatingHandler</c> in an <c>IHttpClientFactory</c> chain is pooled
/// and may outlive the circuit that created it, so it must not capture scoped services. Instead the
/// module clients stamp each request with the store and the events object of their own scope, and the
/// handler reads them back out here.
/// </summary>
internal static class OrbitRequestKeys
{
    public static readonly HttpRequestOptionsKey<ITokenStore> TokenStore = new("orbit.token-store");

    public static readonly HttpRequestOptionsKey<AuthEvents> Events = new("orbit.auth-events");

    /// <summary>Set for the auth endpoints themselves: a 401 there means stop, not refresh.</summary>
    public static readonly HttpRequestOptionsKey<bool> SkipRefresh = new("orbit.skip-refresh");
}
