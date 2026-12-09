using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// Token store that keeps the real persistence in the host. A WASM host passes localStorage helpers,
/// a MAUI host passes SecureStorage ones, and this project stays free of either dependency. The user
/// profile is cached in memory only, because it is not a secret and the host can always re-fetch it.
/// </summary>
public sealed class DelegatingTokenStore : ITokenStore
{
    private readonly Func<CancellationToken, Task<(string? AccessToken, string? RefreshToken)>> _read;
    private readonly Func<string?, string?, Task> _persist;
    private readonly Func<Task>? _clear;

    private readonly SemaphoreSlim _gate = new(1, 1);

    private AuthTokens _cached = AuthTokens.Empty;
    private bool _loaded;

    public DelegatingTokenStore(
        Func<CancellationToken, Task<(string? AccessToken, string? RefreshToken)>> read,
        Func<string?, string?, Task> persist,
        Func<Task>? clear = null)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _persist = persist ?? throw new ArgumentNullException(nameof(persist));
        _clear = clear;
    }

    public async Task<AuthTokens> GetAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _loaded)) return _cached;

        await _gate.WaitAsync(ct);
        try
        {
            if (_loaded) return _cached;

            var (access, refresh) = await _read(ct);
            _cached = Build(access, refresh, _cached.User);
            _loaded = true;
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAsync(AuthTokens tokens, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        await _gate.WaitAsync(ct);
        try
        {
            _cached = tokens;
            _loaded = true;
            await _persist(tokens.AccessToken, tokens.RefreshToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _cached = AuthTokens.Empty;
            _loaded = true;

            if (_clear is null) await _persist(null, null);
            else await _clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Drops the in-process copy so the next read goes back to host storage. Needed when another
    /// component (a login dialog, a deep link) wrote the tokens without going through this client.
    /// </summary>
    public Task ReloadAsync()
    {
        Volatile.Write(ref _loaded, false);
        return Task.CompletedTask;
    }

    private static AuthTokens Build(string? access, string? refresh, AuthUserDto? user)
        => new(access, refresh, user, JwtExpiry.TryRead(access));
}
