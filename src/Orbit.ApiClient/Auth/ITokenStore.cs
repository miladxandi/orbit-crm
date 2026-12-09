using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// What the client knows about the signed-in user. The UI pages are host-agnostic, so the place the
/// tokens live is a host decision: memory for a single-user MAUI app, localStorage for WASM,
/// SecureStorage for MAUI, or a per-circuit store for Blazor Server.
/// </summary>
/// <param name="AccessToken">JWT sent as <c>Authorization: Bearer</c>.</param>
/// <param name="RefreshToken">Rotating refresh token; a reused value ends the session family.</param>
/// <param name="User">Optional cached profile so a page does not need a round trip on first render.</param>
/// <param name="AccessTokenExpiresAtUtc">Known expiry when the host persisted it, otherwise null.</param>
public sealed record AuthTokens(
    string? AccessToken = null,
    string? RefreshToken = null,
    AuthUserDto? User = null,
    DateTime? AccessTokenExpiresAtUtc = null)
{
    public static AuthTokens Empty { get; } = new();

    public bool HasAccessToken => !string.IsNullOrEmpty(AccessToken);

    public bool HasRefreshToken => !string.IsNullOrEmpty(RefreshToken);

    public bool IsSignedIn => HasAccessToken || HasRefreshToken;
}

/// <summary>
/// Storage abstraction used by <see cref="AuthHandler"/> and <c>AuthApiClient</c>. Implementations
/// must be safe to call from several concurrent UI actions.
/// </summary>
public interface ITokenStore
{
    Task<AuthTokens> GetAsync(CancellationToken ct = default);

    Task SetAsync(AuthTokens tokens, CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);
}

public static class TokenStoreExtensions
{
    /// <summary>Stores a fresh pair after login or refresh, keeping the profile when supplied.</summary>
    public static Task SetTokensAsync(this ITokenStore store, LoginResponseDto? login,
        CancellationToken ct = default)
    {
        if (login is null) return store.ClearAsync(ct);

        return store.SetAsync(new AuthTokens(login.AccessToken, login.RefreshToken, login.User,
            login.AccessTokenExpiresAtUtc == default ? null : login.AccessTokenExpiresAtUtc), ct);
    }

    /// <summary>Replaces the cached profile, for example after <c>api/auth/me</c>.</summary>
    public static async Task SetUserAsync(this ITokenStore store, AuthUserDto? user,
        CancellationToken ct = default)
    {
        var current = await store.GetAsync(ct);
        await store.SetAsync(current with { User = user }, ct);
    }
}
