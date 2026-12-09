using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure.Auth;

/// <summary>
/// Creates signed access tokens and hands out the validation parameters the API passes to
/// JwtBearer. Both sides read the same configured key, so a token minted here is accepted there
/// without any extra plumbing.
/// </summary>
public sealed class TokenService
{
    /// <summary>Read by <see cref="HttpCurrentUser"/>; the friendly name never comes from the user table per request.</summary>
    public const string DisplayNameClaim = "display_name";

    /// <summary>One claim per permission code, so authorization needs no database round trip.</summary>
    public const string PermissionClaim = "perm";

    private readonly AuthOptions _options;
    private readonly SymmetricSecurityKey _signingKey;
    private readonly JsonWebTokenHandler _handler = new();

    public TokenService(IOptions<AuthOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;

        // Fail at startup rather than on the first login attempt.
        if (!_options.Validate(out var errors))
            throw new InvalidOperationException(
                $"Orbit authentication is misconfigured. {string.Join(" ", errors)}");

        _signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));

        ValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = _options.Issuer,
            ValidateAudience = true,
            ValidAudience = _options.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _signingKey,
            ValidateLifetime = true,
            // Two minutes absorbs clock drift between the API and a desktop machine. A bigger
            // skew would quietly extend every revoked token.
            ClockSkew = TimeSpan.FromMinutes(2),
            // Kept aligned with the claim types HttpCurrentUser resolves.
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role,
            AuthenticationType = "Bearer"
        };
    }

    /// <summary>Ready to assign to <c>JwtBearerOptions.TokenValidationParameters</c>.</summary>
    public TokenValidationParameters ValidationParameters { get; }

    public TimeSpan AccessTokenLifetime => TimeSpan.FromMinutes(_options.AccessTokenMinutes);

    public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(_options.RefreshTokenDays);

    /// <summary>
    /// Signs a token carrying the caller's identity, role and permission codes. The claims are
    /// written with their full types so they survive either value of JwtBearer's MapInboundClaims.
    /// </summary>
    public IssuedAccessToken CreateAccessToken(User user, IReadOnlyCollection<string> permissions,
        TimeSpan? lifetime = null)
    {
        var now = DateTime.UtcNow;
        var expiresAtUtc = now.Add(lifetime ?? AccessTokenLifetime);
        var jti = Guid.NewGuid().ToString("D");

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(DisplayNameClaim, user.DisplayName),
            // Lets a single token be traced in the audit log and revoked by id if a proxy ever
            // has to drop a session before it expires.
            new(JwtRegisteredClaimNames.Jti, jti)
        ];
        claims.AddRange(permissions.Select(code => new Claim(PermissionClaim, code)));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            NotBefore = now,
            Expires = expiresAtUtc,
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256)
        };

        return new IssuedAccessToken(_handler.CreateToken(descriptor), expiresAtUtc, jti);
    }

    /// <summary>
    /// Refresh tokens are long lived secrets, so only their SHA-256 fingerprint is stored: a
    /// database dump can be replayed by nobody and reveals no valid token.
    /// </summary>
    public static string HashToken(string rawToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(rawToken);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();
    }
}

/// <param name="Token">The compact, signed JWT to return to the client.</param>
/// <param name="ExpiresAtUtc">Expiry shown to the client so it can refresh ahead of time.</param>
/// <param name="Jti">The token id, kept for audit correlation only.</param>
public sealed record IssuedAccessToken(string Token, DateTime ExpiresAtUtc, string Jti);
