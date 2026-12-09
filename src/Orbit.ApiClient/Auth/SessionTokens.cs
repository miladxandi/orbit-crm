using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// Lets the interface end a session through the host's own <see cref="ITokenStore"/> without the UI
/// project referencing this assembly.
/// </summary>
public sealed class SessionTokens(ITokenStore store) : ISignedInSession
{
    public async Task<string?> PeekRefreshTokenAsync(CancellationToken ct = default)
    {
        var tokens = await store.GetAsync(ct);
        return tokens.RefreshToken;
    }

    public Task SaveAsync(LoginResponseDto login, CancellationToken ct = default)
        => store.SetTokensAsync(login, ct);

    public Task ClearAsync(CancellationToken ct = default) => store.ClearAsync(ct);
}
