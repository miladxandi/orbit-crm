using Microsoft.IdentityModel.JsonWebTokens;

namespace Orbit.ApiClient.Auth;

/// <summary>
/// Reads the <c>exp</c> claim out of the access token so the handler can refresh before a request is
/// guaranteed to fail, and so a host that only persisted the raw tokens still gets expiry behaviour.
/// Never throws: an unreadable token simply means "unknown expiry".
/// </summary>
internal static class JwtExpiry
{
    private static readonly JsonWebTokenHandler Reader = new();

    private static readonly Dictionary<string, DateTime?> Cache = [];

    private static readonly object Gate = new();

    public static DateTime? TryRead(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;

        lock (Gate)
        {
            if (Cache.TryGetValue(jwt, out var known)) return known;
        }

        DateTime? value = Read(jwt);

        lock (Gate)
        {
            // Bounded so a long-lived app cannot grow the cache with every rotated token.
            if (Cache.Count > 256) Cache.Clear();
            Cache[jwt] = value;
        }

        return value;
    }

    private static DateTime? Read(string jwt)
    {
        try
        {
            if (!Reader.CanReadToken(jwt)) return null;

            var token = Reader.ReadJsonWebToken(jwt);
            if (token.TryGetPayloadValue<long>("exp", out var seconds)) return FromUnix(seconds);
            if (token.TryGetPayloadValue<string>("exp", out var raw) && long.TryParse(raw, out var parsed))
                return FromUnix(parsed);
        }
        catch (Exception)
        {
            // A malformed or unexpected token shape must not break an API call.
        }

        return null;
    }

    private static DateTime FromUnix(long seconds) => seconds <= 0
        ? DateTime.MinValue
        : DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
}
