namespace Orbit.ApiClient.Auth;

/// <summary>Why the client gave up on the session. Hosts use it to pick a message or a route.</summary>
public enum AuthExpiredReason
{
    /// <summary>No refresh token was stored, so the session cannot be continued.</summary>
    MissingRefreshToken,

    /// <summary>The refresh endpoint answered 4xx: the token was revoked, rotated or expired.</summary>
    RefreshRejected,

    /// <summary>The refresh call threw (network, timeout, malformed answer).</summary>
    RefreshFailed,

    /// <summary>The user signed out on purpose; the session is over but nothing went wrong.</summary>
    ExplicitSignOut
}

/// <summary>
/// Callback surface for the parts of authentication a class library must not own: navigating to the
/// login page, tearing down the circuit, telling the user why. One instance per DI scope, so a
/// Blazor Server host subscribes per circuit and the MAUI host subscribes once.
/// </summary>
public sealed class AuthEvents
{
    /// <summary>Raised when the session is definitively over and the host should show the login screen.</summary>
    public event Func<AuthExpiredReason, CancellationToken, Task>? SignedOut;

    /// <summary>Raised after a successful silent refresh, so the host can re-read its cached user.</summary>
    public event Func<CancellationToken, Task>? TokenRefreshed;

    /// <summary>
    /// Raised once the token pair is stored after a login. Identity-reading services (the client's
    /// <c>ICurrentUser</c>) refresh from here, so a page that renders right after sign-in already sees
    /// the new user instead of waiting for an explicit reload.
    /// </summary>
    public event Func<CancellationToken, Task>? SignedIn;

    internal async Task RaiseSignedInAsync(CancellationToken ct)
    {
        var handlers = SignedIn;
        if (handlers is null) return;

        foreach (var handler in handlers.GetInvocationList().Cast<Func<CancellationToken, Task>>())
        {
            try
            {
                await handler(ct);
            }
            catch (Exception)
            {
                // The session is already valid; an observer that cannot react must not fail the login.
            }
        }
    }

    internal async Task RaiseSignedOutAsync(AuthExpiredReason reason, CancellationToken ct)
    {
        var handlers = SignedOut;
        if (handlers is null) return;

        foreach (var handler in handlers.GetInvocationList()
                     .Cast<Func<AuthExpiredReason, CancellationToken, Task>>())
        {
            try
            {
                await handler(reason, ct);
            }
            catch (Exception)
            {
                // Redirecting to the login page must never turn into a second API failure.
            }
        }
    }

    internal async Task RaiseTokenRefreshedAsync(CancellationToken ct)
    {
        var handlers = TokenRefreshed;
        if (handlers is null) return;

        foreach (var handler in handlers.GetInvocationList().Cast<Func<CancellationToken, Task>>())
        {
            try
            {
                await handler(ct);
            }
            catch (Exception)
            {
                // Same reason as above: observers are fire-and-forget from the handler's point of view.
            }
        }
    }
}
