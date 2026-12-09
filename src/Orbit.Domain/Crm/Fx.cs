using System.ComponentModel.DataAnnotations;

namespace Orbit.Domain.Crm;

/// <summary>
/// One rate a source reported for one currency, kept forever as the history behind
/// <see cref="Currency.ToDefaultRate"/>.
/// <br>
/// Deliberately not an <see cref="Common.EntityBase"/>: like <see cref="WebhookDelivery"/> this is machine
/// traffic that only grows, it is never edited, never soft deleted and carries no owner, so writing it must not
/// open a row in the audit log on every fetch.
/// </summary>
public class CurrencyRate
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The ISO code this number belongs to, e.g. <c>USD</c>.</summary>
    [Required, StringLength(3)]
    public string CurrencyCode { get; set; } = string.Empty;

    /// <summary>
    /// Value of one unit of <see cref="CurrencyCode"/> in the workspace default currency, same meaning as
    /// <see cref="Currency.ToDefaultRate"/>. Stored against the default rather than a base currency so a
    /// consumer never has to know which base the provider quoted.
    /// </summary>
    public decimal ToDefaultRate { get; set; }

    /// <summary>What produced the number, e.g. <c>دستی</c> or <c>open.er-api.com (USD)</c>. Shown in the UI.</summary>
    [Required, StringLength(120)]
    public string Source { get; set; } = string.Empty;

    /// <summary>When Orbit read it. A source's own timestamp is folded into <see cref="SourceNote"/>.</summary>
    public DateTime FetchedAtUtc { get; set; }

    /// <summary>Extra provenance: the provider's quote date, or the operator name for a manual entry.</summary>
    [StringLength(200)]
    public string? SourceNote { get; set; }

    /// <summary>The previous effective rate, so a log line can read «از X به Y» without a second query.</summary>
    public decimal? PreviousRate { get; set; }
}

/// <summary>
/// The feeds <see cref="WorkspaceSettings.RatesSource"/> can name. A value that is not one of these ids is
/// treated as a URL template, which is how an operator points Orbit at an Iranian source they have proven
/// reachable from their own server without waiting for a build.
/// </summary>
public static class FxRateProviders
{
    /// <summary>open.er-api.com — no key, and the only feed measured reachable from the dev machine.</summary>
    public const string ErApi = "er-api";

    /// <summary>The source written for a rate an operator typed in, so history never reads like a fetch.</summary>
    public const string Manual = "دستی";

    public const string DefaultSource = ErApi;

    private const string ErApiTemplate = "https://open.er-api.com/v6/latest/{0}";

    /// <summary>
    /// Turns a stored source into the host-facing label shown in the settings screen and the URL to call.
    /// A template must contain <c>{0}</c>, the base currency, so a copy-pasted address cannot silently query
    /// the wrong market.
    /// </summary>
    public static (string Label, string? UrlTemplate) Resolve(string? source)
    {
        var value = (source ?? string.Empty).Trim();

        if (value.Length == 0 || value.Equals(ErApi, StringComparison.OrdinalIgnoreCase))
            return ("open.er-api.com", ErApiTemplate);

        if (value.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            if (!value.Contains("{0}", StringComparison.Ordinal)) return (HostOf(value), null);
            return (HostOf(value), value);
        }

        return (value, null);
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Host.Length > 0
            ? parsed.Host
            : url;

    /// <summary>Null when the stored source names nothing fetchable, e.g. an unknown provider id.</summary>
    public static string? UrlTemplateOf(string? source) => Resolve(source).UrlTemplate;
}
