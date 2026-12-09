using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record PipelineStageDto(Guid Id, string Name, string? Color, int Probability, bool IsWon, bool IsLost,
    int SortOrder, bool IsActive, int DealCount, decimal ValueInDefault);

public class UpsertPipelineStageRequest
{
    [Required, StringLength(80)]
    public string Name { get; set; } = string.Empty;

    [StringLength(16)]
    public string? Color { get; set; }

    [Range(0, 100)]
    public int Probability { get; set; }

    public bool IsWon { get; set; }

    public bool IsLost { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;
}

public record LeadSourceDto(Guid Id, string Name, string? Color, int SortOrder, bool IsActive, int LeadCount);

public class UpsertLeadSourceRequest
{
    [Required, StringLength(80)]
    public string Name { get; set; } = string.Empty;

    [StringLength(16)]
    public string? Color { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>
/// The last two fields say where <paramref name="ToDefaultRate"/> came from. They are optional because most
/// read paths hand out the number without needing its provenance; the settings screen and the rate history do.
/// </summary>
public record CurrencyDto(string Code, string Name, string Symbol, decimal ToDefaultRate, int MinorUnits,
    bool IsDefault, bool IsActive, int SortOrder, string? RateSource = null, DateTime? RateFetchedAtUtc = null);

public class UpsertCurrencyRequest
{
    [Required, StringLength(3)]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(60)]
    public string Name { get; set; } = string.Empty;

    [StringLength(8)]
    public string Symbol { get; set; } = string.Empty;

    [Range(0.00000001, double.MaxValue)]
    public decimal ToDefaultRate { get; set; } = 1m;

    [Range(0, 4)]
    public int MinorUnits { get; set; }

    public bool IsDefault { get; set; }

    public bool IsActive { get; set; } = true;

    public int SortOrder { get; set; }
}

public class UpdateWorkspaceSettingsRequest
{
    [Required, StringLength(120)]
    public string WorkspaceName { get; set; } = "Orbit";

    [Required, StringLength(64)]
    public string TimeZoneId { get; set; } = "Asia/Tehran";

    [Required, StringLength(3)]
    public string DefaultCurrencyCode { get; set; } = "IRR";

    [Range(0, 6)]
    public int WeekStartsOn { get; set; } = 6;

    public bool FollowUpRemindersEnabled { get; set; } = true;

    [Range(0, 1440)]
    public int ReminderMinutesBeforeCall { get; set; } = 15;

    [Range(0, double.MaxValue)]
    public decimal MonthlyRevenueTarget { get; set; }
}

public record WorkspaceSettingsDto(string WorkspaceName, string TimeZoneId, string DefaultCurrencyCode,
    string? DefaultCurrencyName, int WeekStartsOn, bool FollowUpRemindersEnabled,
    int ReminderMinutesBeforeCall, decimal MonthlyRevenueTarget, DateTime UpdatedAtUtc);

public record TeamMemberDto(Guid Id, string UserName, string Email, string DisplayName, UserRole Role,
    string RoleLabel, string? JobTitle, string? PhoneNumber, bool IsActive, string AvatarColor,
    Guid? ManagerId, string? ManagerName, int OpenDeals, decimal OpenPipelineInDefault);

public class UpsertTeamMemberRequest
{
    [Required, StringLength(60)]
    public string UserName { get; set; } = string.Empty;

    [EmailAddress, StringLength(160)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(120)]
    public string DisplayName { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.SalesRepresentative;

    [StringLength(120)]
    public string? JobTitle { get; set; }

    [StringLength(40)]
    public string? PhoneNumber { get; set; }

    public Guid? ManagerId { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Required on create; optional on update (blank keeps the current password).</summary>
    [StringLength(100, MinimumLength = 8)]
    public string? Password { get; set; }
}

public record AuditLogDto(Guid Id, string UserName, string Action, string EntityType, Guid EntityId,
    string? ChangesJson, string? IpAddress, DateTime CreatedAtUtc);

public class AuditLogFilters : ListQuery
{
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public Guid? UserId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
}

public record SearchHitDto(string Section, string Label, string SubLabel, string? Meta, Guid Id, string Route);

public record GlobalSearchDto(string Query, IReadOnlyList<SearchHitDto> Accounts,
    IReadOnlyList<SearchHitDto> Contacts, IReadOnlyList<SearchHitDto> Leads,
    IReadOnlyList<SearchHitDto> Opportunities, int TotalCount);

/// <summary>
/// Currencies plus the rate table, used by the money formatter everywhere.
/// <paramref name="RatesSource"/> is what wrote the newest rate (a feed host or «دستی»), while
/// <paramref name="RatesSourceConfigured"/> is the feed the workspace is configured to read next — after someone
/// types a rate by hand the two disagree, and the settings field has to show the configured one.
/// <paramref name="RatesAutoRefresh"/> is the workspace switch, so a screen can say whether these numbers move
/// by themselves.
/// </summary>
public record MoneyContextDto(string DefaultCurrencyCode, IReadOnlyList<CurrencyDto> Currencies,
    DateTime RatesUpdatedAtUtc, string? RatesSource = null, bool RatesAutoRefresh = false,
    string? RatesSourceConfigured = null);

/// <summary>One currency whose rate a refresh moved, with both numbers for the «از … به …» line.</summary>
public record FxRateChangeDto(string Code, decimal From, decimal To, decimal DeltaPercent);

/// <summary>
/// The two rate knobs on the settings screen. <paramref name="Source"/> is a built-in provider id or a full URL
/// template containing <c>{0}</c> as the base currency, so an operator can repoint the feed at a source they
/// have proven reachable from their own server.
/// </summary>
public class UpdateRatesRequest
{
    public bool AutoRefresh { get; set; }

    [Required, StringLength(300)]
    public string Source { get; set; } = "er-api";
}

/// <summary>The outcome of «دریافت نرخ», reported back instead of only written to a log.</summary>
public record FxRefreshResultDto(bool Ok, string Source, DateTime FetchedAtUtc,
    IReadOnlyList<FxRateChangeDto> Changes, IReadOnlyList<string> Unpriced, string? Error, string? Warning);
