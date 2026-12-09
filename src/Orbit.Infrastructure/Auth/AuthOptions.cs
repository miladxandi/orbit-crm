using System.Text;

namespace Orbit.Infrastructure.Auth;

/// <summary>
/// Authentication settings, bound from the "Orbit:Auth" configuration section.
/// The signing key comes from configuration (user-secrets in development, environment
/// or a secret store in production) and must never be committed.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Orbit:Auth";

    /// <summary>HMAC-SHA256 needs 256 bits of key material; shorter keys are rejected.</summary>
    public const int MinimumSigningKeyBytes = 32;

    /// <summary>Who signs the token, checked on every request.</summary>
    public string Issuer { get; set; } = "Orbit.Crm";

    /// <summary>Who the token is meant for; the web app and the MAUI app share one audience.</summary>
    public string Audience { get; set; } = "Orbit.Crm";

    public string SigningKey { get; set; } = string.Empty;

    /// <summary>A desk user works in one long session, so the access token lives a full working day.</summary>
    public int AccessTokenMinutes { get; set; } = 480;

    /// <summary>How long a signed-in device may keep refreshing without typing a password again.</summary>
    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>
    /// Collects every problem at once so a misconfigured deployment sees the whole list in the
    /// startup log instead of fixing one key, restarting, and hitting the next one.
    /// </summary>
    public bool Validate(out string[] errors)
    {
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(Issuer))
            problems.Add($"{SectionName}:{nameof(Issuer)} is required.");

        if (string.IsNullOrWhiteSpace(Audience))
            problems.Add($"{SectionName}:{nameof(Audience)} is required.");

        var keyLength = Encoding.UTF8.GetByteCount(SigningKey);
        if (keyLength == 0)
            problems.Add($"{SectionName}:{nameof(SigningKey)} is required. Supply it through environment " +
                         "variables or user-secrets, never through source control.");
        else if (keyLength < MinimumSigningKeyBytes)
            problems.Add($"{SectionName}:{nameof(SigningKey)} must be at least {MinimumSigningKeyBytes} " +
                         $"bytes for HMAC-SHA256, but it is {keyLength}.");

        if (AccessTokenMinutes <= 0)
            problems.Add($"{SectionName}:{nameof(AccessTokenMinutes)} must be a positive number of minutes.");

        if (RefreshTokenDays <= 0)
            problems.Add($"{SectionName}:{nameof(RefreshTokenDays)} must be a positive number of days.");

        errors = [.. problems];
        return errors.Length == 0;
    }
}
