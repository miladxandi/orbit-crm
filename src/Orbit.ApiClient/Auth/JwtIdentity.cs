using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Orbit.Domain;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// What the access token itself says about the caller. <c>Orbit.Api</c> signs the identity, the role and
/// one <c>perm</c> claim per permission into the JWT, so a client can answer every synchronous
/// <c>ICurrentUser</c> question — including <c>Has(permission)</c> — without a round trip, exactly like
/// <c>HttpCurrentUser</c> does on the server.
/// </summary>
internal sealed record AccessTokenInfo(DateTime? ExpiresAtUtc, Guid? UserId, string? UserName,
    string? DisplayName, UserRole? Role, IReadOnlyList<string> Permissions);

/// <summary>
/// Reads those claims. Never throws: an unreadable or unexpected token simply yields <c>null</c> and the
/// caller falls back to the profile stored alongside the tokens.
/// </summary>
internal static class JwtIdentity
{
    private const string DisplayNameClaim = "display_name";
    private const string PermissionClaim = "perm";

    private static readonly JsonWebTokenHandler Reader = new();

    private static readonly Dictionary<string, AccessTokenInfo?> Cache = [];

    private static readonly object Gate = new();

    public static AccessTokenInfo? TryRead(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;

        lock (Gate)
        {
            if (Cache.TryGetValue(jwt, out var known)) return known;
        }

        var value = Read(jwt);

        lock (Gate)
        {
            // Bounded so a long-lived app cannot grow the cache with every rotated token.
            if (Cache.Count > 256) Cache.Clear();
            Cache[jwt] = value;
        }

        return value;
    }

    private static AccessTokenInfo? Read(string jwt)
    {
        try
        {
            if (!Reader.CanReadToken(jwt)) return null;

            var token = Reader.ReadJsonWebToken(jwt);

            var role = Enum.TryParse<UserRole>(Value(token, ClaimTypes.Role, "role"), out var parsed)
                ? parsed
                : (UserRole?)null;

            var permissions = new List<string>();
            foreach (var claim in token.Claims)
                if (claim.Type == PermissionClaim && !string.IsNullOrEmpty(claim.Value))
                    permissions.Add(claim.Value);

            return new AccessTokenInfo(
                Expiry(token),
                Guid.TryParse(Value(token, ClaimTypes.NameIdentifier, "nameid", "sub"), out var id)
                    ? id
                    : null,
                Value(token, ClaimTypes.Name, "unique_name", "upn"),
                Value(token, DisplayNameClaim),
                role,
                permissions);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static DateTime? Expiry(JsonWebToken token)
    {
        if (token.TryGetPayloadValue<long>("exp", out var seconds)) return FromUnix(seconds);
        if (token.TryGetPayloadValue<string>("exp", out var raw) && long.TryParse(raw, out var parsed))
            return FromUnix(parsed);

        return null;
    }

    private static DateTime FromUnix(long seconds) => seconds <= 0
        ? DateTime.MinValue
        : DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    /// <summary>First non-empty match, because the claim type depends on how the token was mapped.</summary>
    private static string? Value(JsonWebToken token, params string[] types)
    {
        foreach (var claim in token.Claims)
        {
            foreach (var type in types)
                if (string.Equals(claim.Type, type, StringComparison.Ordinal) &&
                    !string.IsNullOrEmpty(claim.Value))
                    return claim.Value;
        }

        return null;
    }
}
