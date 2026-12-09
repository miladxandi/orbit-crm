using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Orbit.Application;
using Orbit.Domain;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure.Auth;

/// <summary>
/// Turns a raw API key into the claim set an access token carries, so permission policies and data scope treat a
/// machine caller exactly like the person the key belongs to. Only the SHA-256 fingerprint is stored, which makes
/// the lookup a unique index hit and keeps a database copy useless as a credential.
/// </summary>
public sealed class ApiKeyAuthenticator(OrbitDbContext db, IMemoryCache cache)
{
    /// <summary>Authentication scheme name, also the identity type stamped on the principal.</summary>
    public const string Scheme = "orbit-api-key";

    public const string HeaderName = "X-Orbit-Key";
    public const string RawPrefix = "orbit_";

    /// <summary>Lets the rate limiter budget a key separately from the human behind it.</summary>
    public const string KeyIdClaim = "orbit_key";

    /// <summary>
    /// How long a resolved key stays cached. Revoking removes the entry in the same process, so this only bounds
    /// how stale a permission change can be — and it is fresher than an access token, which freezes them longer.
    /// </summary>
    public static readonly TimeSpan ResolveWindow = TimeSpan.FromSeconds(60);

    /// <summary>A key that has not been used for this long gets its usage stamp written again.</summary>
    private static readonly TimeSpan StampWindow = TimeSpan.FromSeconds(60);

    /// <summary>The stored form of a key: what a leak of the table cannot be replayed as.</summary>
    public static string Hash(string rawKey) => TokenService.HashToken(rawKey);

    public static string CacheKey(string tokenHash) => "orbit:apikey:" + tokenHash;

    /// <summary>
    /// Resolves a key to its caller, or null when it is absent, unknown, revoked, expired, or its owner is
    /// deactivated. A null answer is not a failure: the bearer token scheme still gets the request.
    /// </summary>
    public async Task<ClaimsPrincipal?> ResolveAsync(string? rawKey, CancellationToken ct = default)
    {
        var key = rawKey?.Trim();
        if (!LooksLikeKey(key)) return null;

        var tokenHash = Hash(key!);
        var grant = await cache.GetOrCreateAsync(CacheKey(tokenHash), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = ResolveWindow;
            return await LoadAsync(tokenHash, ct);
        });

        return grant is null ? null : Principal(grant);
    }

    /// <summary>Drops a cached resolution so a revocation takes effect on the next request, not the next minute.</summary>
    public void Invalidate(string tokenHash) => cache.Remove(CacheKey(tokenHash));

    /// <summary>Accepts either transport: the dedicated header, or a bearer value with the orbit prefix.</summary>
    public static string? ReadFrom(string? headerValue, string? authorizationHeader)
    {
        if (LooksLikeKey(headerValue)) return headerValue!.Trim();

        const string bearer = "Bearer ";
        if (authorizationHeader is { Length: > 7 } auth && auth.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
        {
            var token = auth[bearer.Length..].Trim();
            if (LooksLikeKey(token)) return token;
        }

        return null;
    }

    private static bool LooksLikeKey(string? value)
        => value is { Length: >= 32 } && value.StartsWith(RawPrefix, StringComparison.Ordinal);

    private async Task<Grant?> LoadAsync(string tokenHash, CancellationToken ct)
    {
        var row = await db.ApiKeys.AsNoTracking()
            .Include(k => k.User!).ThenInclude(u => u!.Permissions)
            .FirstOrDefaultAsync(k => k.TokenHash == tokenHash, ct);

        if (row is null || row.RevokedAtUtc is not null) return null;
        if (row.ExpiresAtUtc is { } expires && expires <= DateTime.UtcNow) return null;

        var user = row.User;
        if (user is null || !user.IsActive) return null;

        var now = DateTime.UtcNow;
        if (now - row.LastUsedAtUtc > StampWindow)
        {
            // A direct update: the usage stamp is bookkeeping, not something the audit trail should repeat.
            await db.ApiKeys.Where(k => k.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAtUtc, now), ct);
        }

        return new Grant(row.Id, user.Id, user.UserName, user.DisplayName, user.Role,
            [.. Permissions.Merge(user.Role, user.Permissions)]);
    }

    private static ClaimsPrincipal Principal(Grant grant)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, grant.UserId.ToString()),
            new(ClaimTypes.Name, grant.UserName),
            new(ClaimTypes.Role, grant.Role.ToString()),
            new(TokenService.DisplayNameClaim, grant.DisplayName),
            new(KeyIdClaim, grant.KeyId.ToString())
        ];
        claims.AddRange(grant.Permissions.Select(code => new Claim(TokenService.PermissionClaim, code)));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme, ClaimTypes.Name, ClaimTypes.Role));
    }

    private sealed record Grant(Guid KeyId, Guid UserId, string UserName, string DisplayName, UserRole Role,
        List<string> Permissions);
}
