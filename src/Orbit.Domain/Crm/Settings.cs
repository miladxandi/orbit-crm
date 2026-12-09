using System.ComponentModel.DataAnnotations;

namespace Orbit.Domain.Crm;

/// <summary>Single-row workspace configuration edited in Settings.</summary>
public class WorkspaceSettings
{
    public int Id { get; set; } = 1;

    [Required, StringLength(120)]
    public string WorkspaceName { get; set; } = "Orbit";

    [Required, StringLength(64)]
    public string TimeZoneId { get; set; } = "Asia/Tehran";

    /// <summary>ISO code of the currency every total is reported in.</summary>
    [Required, StringLength(3)]
    public string DefaultCurrencyCode { get; set; } = Currencies.Default;

    /// <summary>0 = Sunday, 1 = Monday ... matches DayOfWeek.</summary>
    public int WeekStartsOn { get; set; } = 6;

    public bool FollowUpRemindersEnabled { get; set; } = true;

    public int ReminderMinutesBeforeCall { get; set; } = 15;

    /// <summary>Monthly revenue target shown on the dashboard, in default currency.</summary>
    public decimal MonthlyRevenueTarget { get; set; }

    [StringLength(8)]
    public string? LogoColor { get; set; }

    /// <summary>
    /// Whether the background worker is allowed to rewrite <see cref="Currency.ToDefaultRate"/> on its own.
    /// Off by default: a feed can move the rial by tens of percent overnight, and every total, report and target
    /// in the workspace is multiplied by it, so an unattended rewrite is a business decision, not a refresh.
    /// </summary>
    public bool RatesAutoRefresh { get; set; }

    /// <summary>
    /// Where a refresh reads from: a built-in provider id (see <c>FxRateProviders</c>) or a full URL template
    /// containing <c>{0}</c> as the base currency, for an operator who has proven an Iranian source reachable from
    /// their own server. The response must be the <c>{"rates":{"IRR":…}}</c> shape.
    /// </summary>
    [StringLength(300)]
    public string RatesSource { get; set; } = FxRateProviders.DefaultSource;

    public DateTime UpdatedAtUtc { get; set; }
}
