using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Ui.Services;

/// <summary>
/// The signed-in person as the UI sees it: the rich profile from <see cref="IAuthService"/> plus
/// the permission checks every screen needs. Identity itself comes from <see cref="ICurrentUser"/>,
/// which the hosting client fills from its token store, so the same pages work on Web and MAUI.
/// </summary>
public sealed class OrbitSession(IAuthService auth, ICurrentUser currentUser, ISignedInSession? tokens = null)
{
    private AuthUserDto? _profile;
    private Guid? _profileFor;
    private AuthInfoDto? _info;

    public event Action? Changed;

    public bool IsSignedIn => currentUser.IsAuthenticated;

    /// <summary>
    /// Whether the server refuses every write. The banner in the shell and the wording on the sign-in card
    /// both come from this, so a deployment never has to be told twice which mode it is in.
    /// </summary>
    public bool IsDemo => _info?.Demo ?? false;

    /// <summary>The sentence the server answers a refused write with, shown as-is wherever it is needed.</summary>
    public string? DemoNotice => _info?.DemoNotice;

    /// <summary>The caller's identity and permissions as the API token reports them.</summary>
    public ICurrentUser CurrentUser => currentUser;

    public AuthUserDto? User => _profile;

    public string DisplayName => _profile?.DisplayName ?? currentUser.DisplayName;

    /// <summary>Fallback zone until the profile arrives; the workspace runs on Tehran time.</summary>
    public string TimeZoneId => _profile?.TimeZoneId ?? "Asia/Tehran";

    public TimeZoneInfo Zone => Resolve(TimeZoneId);

    public bool Can(string permission) => currentUser.Has(permission);

    public bool CanAny(params string[] permissions)
    {
        foreach (var permission in permissions)
        {
            if (currentUser.Has(permission)) return true;
        }

        return false;
    }

    /// <summary>
    /// Pulls the profile when the identity changed. Pages call this once in
    /// <c>OnInitializedAsync</c>; it is a no-op while the same user stays signed in.
    /// </summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        // On a cold circuit the host's storage may still be answering, and an identity read before it
        // arrives looks signed out. The restore is awaited once here so the first render is the real one.
        if (currentUser is IRestoringCurrentUser restoring) await restoring.RestoreAsync(ct);

        var id = currentUser.UserId;
        if (id is null || _profileFor == id) return;

        _profile = await auth.MeAsync(id.Value, ct);
        _profileFor = id;
        await InfoAsync(ct);
        Changed?.Invoke();
    }

    /// <summary>
    /// Asks the server whether this is the read-only demo. Safe before a session exists — that is exactly when
    /// the sign-in card needs the answer — and cached on both sides, so calling it from every screen is free.
    /// </summary>
    public async Task<AuthInfoDto> InfoAsync(CancellationToken ct = default)
    {
        if (_info is not null) return _info;

        try
        {
            _info = await auth.InfoAsync(ct);
        }
        catch (Exception)
        {
            // A question about the deployment is never a reason to fail a sign-in.
            _info = new AuthInfoDto(false, null);
        }

        Changed?.Invoke();
        return _info;
    }

    /// <summary>
    /// Adopts a successful login: the tokens go to the host's storage through the same seam sign-out
    /// uses, and the profile is taken straight from the response instead of fetched again.
    /// </summary>
    public async Task SignInAsync(LoginResponseDto response, CancellationToken ct = default)
    {
        if (tokens is not null) await tokens.SaveAsync(response, ct);

        _profile = response.User;
        _profileFor = response.User.Id;
        Changed?.Invoke();
    }

    /// <summary>
    /// Ends the session: revokes the rotating token when the host exposes one, then forgets the profile.
    /// A failure on the way out never traps the user inside the app.
    /// </summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        string? refreshToken = null;
        if (tokens is not null)
        {
            try
            {
                refreshToken = await tokens.PeekRefreshTokenAsync(ct);
            }
            catch (Exception)
            {
                // Without the token there is nothing to revoke; the local session still ends.
            }
        }

        if (refreshToken is null)
        {
            await ClearAsync(ct);
            return;
        }

        await SignOutAsync(refreshToken, ct);
    }

    public async Task SignOutAsync(string refreshToken, CancellationToken ct = default)
    {
        try
        {
            await auth.LogoutAsync(refreshToken, ct);
        }
        catch (Exception)
        {
            // A dead session on the server must not trap the user in the app.
        }

        await ClearAsync(ct);
    }

    private async Task ClearAsync(CancellationToken ct)
    {
        if (tokens is not null)
        {
            try
            {
                await tokens.ClearAsync(ct);
            }
            catch (Exception)
            {
                // Storage that cannot be cleared is still gone from this session.
            }
        }

        _profile = null;
        _profileFor = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// With ICU installed both IANA and Windows ids resolve, which covers Web and MAUI. Only a
    /// target without the zone database falls back, and a whole UTC day of skew beats a crash.
    /// </summary>
    private static TimeZoneInfo Resolve(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;
}
