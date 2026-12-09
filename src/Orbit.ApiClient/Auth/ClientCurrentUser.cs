using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Domain;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// The caller as the HTTP client knows them. The API signs identity, role and permission codes into the
/// access token, so every member of <see cref="ICurrentUser"/> answers from the stored token without a
/// round trip — which matters because pages read permissions during rendering, where an await is not an
/// option. <c>TeamOwnerIds</c> is the one thing a token cannot carry, so it is filled asynchronously from
/// <c>api/team</c> for a manager and stays empty for anybody else.
/// </summary>
public sealed class ClientCurrentUser : ICurrentUser, IRestoringCurrentUser, IDisposable
{
    private readonly ITokenStore _store;
    private readonly AuthEvents _events;
    private readonly ITeamService _team;
    private readonly ILogger<ClientCurrentUser>? _log;
    private readonly Task _warm;

    private AuthTokens _tokens = AuthTokens.Empty;
    private AccessTokenInfo? _claims;
    private IReadOnlyCollection<Guid> _teamOwnerIds = [];
    private HashSet<string>? _permissionSet;
    private Guid _permissionSetFor;

    public ClientCurrentUser(ITokenStore store, AuthEvents events, ITeamService team,
        ILogger<ClientCurrentUser>? log = null)
    {
        _store = store;
        _events = events;
        _team = team;
        _log = log;

        _events.SignedIn += OnSessionChangedAsync;
        _events.SignedOut += OnSessionEndedAsync;

        // A host that restored persisted tokens raises no event, so read the store once up front.
        _warm = WarmAsync();
    }

    public bool IsAuthenticated => _tokens.IsSignedIn;

    public Guid? UserId => _claims?.UserId ?? _tokens.User?.Id;

    public string UserName => _claims?.UserName ?? _tokens.User?.UserName ?? string.Empty;

    public string DisplayName => _claims?.DisplayName ?? _tokens.User?.DisplayName ?? UserName;

    public UserRole Role => _claims?.Role ?? _tokens.User?.Role ?? UserRole.SalesRepresentative;

    public DataScope Scope => DataScopes.For(Role);

    public IReadOnlyCollection<Guid> TeamOwnerIds => _teamOwnerIds;

    public bool Has(string permission)
    {
        if (!IsAuthenticated) return false;

        var granted = Granted;
        if (granted.Count == 0) return Permissions.IsAllowed(Role, permission);

        // Rebuilt only when the identity behind the token changes, not on every cell of a table.
        var stamp = UserId ?? Guid.Empty;
        var set = _permissionSet;
        if (set is null || _permissionSetFor != stamp)
        {
            set = new HashSet<string>(granted, StringComparer.Ordinal);
            _permissionSet = set;
            _permissionSetFor = stamp;
        }

        return set.Contains(permission);
    }

    private IReadOnlyList<string> Granted
        => _claims is { Permissions.Count: > 0 } fromToken
            ? fromToken.Permissions
            : _tokens.User?.Permissions ?? [];

    /// <summary>
    /// The constructor's read, handed to the page that is about to render. Deciding "signed out" while
    /// the host's storage is still answering is what a refresh looks like, and it logs the user out.
    /// </summary>
    public Task RestoreAsync(CancellationToken ct = default) => _warm;

    /// <summary>
    /// Re-reads the store. Hosts can await it after restoring a session; the sign-in and sign-out events
    /// call it on their own, so a page rendered right after login is already correct.
    /// </summary>
    public async Task SyncAsync(CancellationToken ct = default)
    {
        var tokens = await _store.GetAsync(ct);

        _tokens = tokens;
        _claims = JwtIdentity.TryRead(tokens.AccessToken);
        _permissionSet = null;

        if (Scope == DataScope.Team) await LoadTeamOwnerIdsAsync(ct);
        else _teamOwnerIds = [];
    }

    /// <summary>
    /// The manager's own roster, which is the set the server scopes their reads to. A caller without the
    /// team permission, or a failed call, simply leaves the list empty: the server is what actually
    /// enforces scope, this only feeds UI hints.
    /// </summary>
    public async Task LoadTeamOwnerIdsAsync(CancellationToken ct = default)
    {
        if (Scope != DataScope.Team || UserId is not { } managerId) return;

        try
        {
            var members = await _team.ListAsync(includeInactive: false, ct);

            var ids = new List<Guid>(members.Count + 1) { managerId };
            foreach (var member in members) ids.Add(member.Id);

            _teamOwnerIds = ids;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogDebug(ex, "Team scope is unavailable to this caller");
            _teamOwnerIds = [];
        }
    }

    private Task OnSessionChangedAsync(CancellationToken ct) => SyncAsync(ct);

    /// <summary>Constructor warm-up: a store that is still restoring must not crash the circuit.</summary>
    private async Task WarmAsync()
    {
        try
        {
            await SyncAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogDebug(ex, "No stored session to adopt yet");
        }
    }

    private Task OnSessionEndedAsync(AuthExpiredReason reason, CancellationToken ct) => SyncAsync(ct);

    public void Dispose()
    {
        _events.SignedIn -= OnSessionChangedAsync;
        _events.SignedOut -= OnSessionEndedAsync;
    }
}
