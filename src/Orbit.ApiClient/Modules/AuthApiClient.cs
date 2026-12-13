using System.Net.Http.Json;
using Orbit.ApiClient.Auth;
using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>AuthService</c>. It is also the only module client that writes the
/// token store, because login is where the session starts; every other client only reads it through
/// <see cref="AuthHandler"/>.
/// </summary>
/// <remarks>
/// The <c>ipAddress</c> arguments of the interface exist for the server's audit trail and are taken from
/// the connection by the API, so they are deliberately not sent in the body.
/// </remarks>
public sealed class AuthApiClient(OrbitHttpClient api, ITokenStore tokens, AuthEvents events,
    OrbitClientOptions options) : IAuthService
{
    private const string Root = "api/auth";

    // Memoized on purpose: whether a deployment is a demo cannot change while a client is running, and the
    // login screen, the shell banner and every failed write ask the same question.
    private Task<AuthInfoDto>? info;

    /// <summary>
    /// Whether the server is a demo. Never throws: an API old enough to lack the endpoint, or a network that
    /// is down at the worst moment, only costs the visitor the demo notice — not the ability to sign in.
    /// </summary>
    public Task<AuthInfoDto> InfoAsync(CancellationToken ct = default)
        => info ??= ProbeAsync(ct);

    private async Task<AuthInfoDto> ProbeAsync(CancellationToken ct)
    {
        try
        {
            return await api.GetAsync<AuthInfoDto>($"{Root}/info", ct);
        }
        catch (Exception)
        {
            return new AuthInfoDto(false, null);
        }
    }

    public async Task<LoginResponseDto> LoginAsync(LoginRequest request, string ipAddress,
        CancellationToken ct = default)
    {
        var payload = new
        {
            request.UserNameOrEmail,
            request.Password,
            request.DemoRole,
            Client = string.IsNullOrWhiteSpace(request.Client) ? options.ClientName : request.Client
        };

        // SkipRefresh: a rejected login is a rejected login, never an invitation to rotate a token.
        var response = await api.PostAsync<LoginResponseDto>($"{Root}/login", payload, ct, skipRefresh: true);
        await tokens.SetTokensAsync(response, ct);

        // Tells the client's ICurrentUser (and the host's UI) that the session now exists.
        await events.RaiseSignedInAsync(ct);

        return response;
    }

    public async Task<LoginResponseDto> RefreshAsync(string refreshToken, string ipAddress,
        CancellationToken ct = default)
    {
        var response = await api.PostAsync<LoginResponseDto>($"{Root}/refresh",
            new { RefreshToken = refreshToken }, ct, skipRefresh: true);

        await tokens.SetTokensAsync(response, ct);
        await events.RaiseSignedInAsync(ct);
        return response;
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken ct = default)
    {
        try
        {
            await api.PostAsync($"{Root}/logout", new { RefreshToken = refreshToken }, ct, skipRefresh: true);
        }
        finally
        {
            // Local signs out even when the server call failed: the tokens are useless after a reload.
            await tokens.ClearAsync(ct);
            await events.RaiseSignedOutAsync(AuthExpiredReason.ExplicitSignOut, ct);
        }
    }

    public async Task<AuthUserDto> MeAsync(Guid userId, CancellationToken ct = default)
    {
        // The token identifies the caller, so userId is only kept for interface parity.
        var user = await api.GetAsync<AuthUserDto>($"{Root}/me", ct);
        await tokens.SetUserAsync(user, ct);
        return user;
    }

    public Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default)
        => api.PostAsync($"{Root}/change-password", request, ct);
}
