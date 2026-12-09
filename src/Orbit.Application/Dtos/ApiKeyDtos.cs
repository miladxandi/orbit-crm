using Orbit.Domain;

namespace Orbit.Application.Dtos;

/// <summary>
/// A machine key as the settings screen shows it. The stored hash never leaves the server, and the raw value
/// is carried by <see cref="CreatedApiKeyDto"/> alone, so a list can be read without exposing credentials.
/// </summary>
public record ApiKeyDto(Guid Id, string Name, string Prefix, Guid UserId, string UserName, string OwnerName,
    DateTime CreatedAtUtc, DateTime? ExpiresAtUtc, DateTime LastUsedAtUtc, DateTime? RevokedAtUtc,
    bool IsActive);

public class CreateApiKeyRequest
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Days of validity. Null keeps the key open-ended, which is what a long-lived integration wants.</summary>
    public int? ExpiresInDays { get; set; }
}

/// <summary>The one response that carries the secret. Every later read of the same key returns only the prefix.</summary>
public record CreatedApiKeyDto(ApiKeyDto Key, string RawKey);
