using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// In-memory store. Correct for a desktop MAUI app and for a Blazor Server app where the DI scope is
/// the circuit; a host that needs the session to survive a reload registers
/// <see cref="DelegatingTokenStore"/> instead.
/// </summary>
public sealed class MemoryTokenStore : ITokenStore
{
    private AuthTokens _current = AuthTokens.Empty;

    public Task<AuthTokens> GetAsync(CancellationToken ct = default) => Task.FromResult(_current);

    public Task SetAsync(AuthTokens tokens, CancellationToken ct = default)
    {
        // Reference assignment is atomic, so readers either see the old or the new snapshot.
        _current = tokens ?? AuthTokens.Empty;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct = default)
    {
        _current = AuthTokens.Empty;
        return Task.CompletedTask;
    }

    /// <summary>Seed the store from a login that happened outside the client, e.g. server-side render.</summary>
    public void Seed(string accessToken, string refreshToken, AuthUserDto? user = null,
        DateTime? expiresAtUtc = null) => _current = new AuthTokens(accessToken, refreshToken, user, expiresAtUtc);
}
