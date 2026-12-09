using Orbit.Domain.Common;

namespace Orbit.Domain.Identity;

public class User : EntityBase
{
    public string UserName { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.SalesRepresentative;

    public string? PhoneNumber { get; set; }

    public string? JobTitle { get; set; }

    /// <summary>Sales manager a representative reports to; used for team scoping.</summary>
    public Guid? ManagerId { get; set; }

    public User? Manager { get; set; }

    public bool IsActive { get; set; } = true;

    public string AvatarColor { get; set; } = "#5546DE";

    public string TimeZoneId { get; set; } = "Asia/Tehran";

    public string Language { get; set; } = "fa";

    public ICollection<CurrencyPreference> CurrencyPreferences { get; set; } = [];

    public ICollection<UserPermission> Permissions { get; set; } = [];

    public List<User> DirectReports { get; set; } = [];

    public bool CanManageEverything => Role is UserRole.Administrator or UserRole.SalesManager;
}

/// <summary>Per-user override of a permission code, on top of the role defaults.</summary>
public class UserPermission
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string Code { get; set; } = string.Empty;

    public bool Granted { get; set; } = true;
}

public class RefreshToken : EntityBase
{
    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; set; }

    public string ReplacedByTokenHash { get; set; } = string.Empty;

    public string CreatedByIp { get; set; } = string.Empty;

    public bool IsValid => RevokedAtUtc == null && ExpiresAtUtc > DateTime.UtcNow;
}

/// <summary>
/// A key a machine uses instead of a desk session: it authenticates as the user it belongs to, so data scope and
/// permissions are the same rules the person has in the app. Like the refresh token it is stored only as a
/// SHA-256 fingerprint, and the raw value is handed out once at creation.
/// </summary>
public class ApiKey : EntityBase
{
    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string Name { get; set; } = string.Empty;

    public string TokenHash { get; set; } = string.Empty;

    /// <summary>The first characters of the raw key: enough to recognise a key in a list without revealing it.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>Null means the key stays valid until it is revoked.</summary>
    public DateTime? ExpiresAtUtc { get; set; }

    /// <summary>Stamped at most once a minute per key, so authenticating never costs a write per request.</summary>
    public DateTime LastUsedAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; set; }

    public string CreatedByIp { get; set; } = string.Empty;

    public bool IsValid => RevokedAtUtc == null && (ExpiresAtUtc == null || ExpiresAtUtc > DateTime.UtcNow);
}

/// <summary>Per-user display preference for a currency (symbol, decimals, grouping).</summary>
public class CurrencyPreference
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string CurrencyCode { get; set; } = string.Empty;

    public bool ShowThousandsSeparator { get; set; } = true;
}
