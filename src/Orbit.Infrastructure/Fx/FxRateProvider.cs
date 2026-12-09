using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Fx;

/// <summary>What a feed answered: how many units of each currency one unit of the base buys.</summary>
public sealed record FxQuote(string BaseCode, DateTime? QuotedAtUtc, IReadOnlyDictionary<string, decimal> UnitsPerBase)
{
    /// <summary>One unit of <paramref name="code"/> expressed in the workspace default currency.</summary>
    public decimal? ToDefaultRate(string code, string defaultCode)
    {
        if (!UnitsPerBase.TryGetValue(code, out var own) || own <= 0m) return null;
        if (string.Equals(code, defaultCode, StringComparison.OrdinalIgnoreCase)) return 1m;
        if (!UnitsPerBase.TryGetValue(defaultCode, out var target) || target <= 0m) return null;

        // 1 unit of code = own⁻¹ base = own⁻¹ × target units of the default currency.
        return Math.Round(target / own, 8, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// A source of exchange rates. Kept as one method returning a normalised map so a second feed — an Iranian
/// free-market one, once its reachability is proven from the deployment server — is an implementation, not a
/// change to everything downstream.
/// </summary>
public interface IFxRateProvider
{
    /// <summary>The label written into <see cref="CurrencyRate.Source"/> for numbers this provider produced.</summary>
    string SourceLabel { get; }

    /// <summary>The provider's own quote time, for <see cref="CurrencyRate.SourceNote"/>.</summary>
    string? QuoteNote { get; }

    /// <summary>Null when the feed is unreachable or answered with something that is not a rate table.</summary>
    Task<FxQuote?> GetAsync(string baseCode, CancellationToken ct = default);
}

/// <summary>
/// The default feed: <c>open.er-api.com</c>, no API key, one request for every currency. Measured from the
/// development machine at HTTP 200 in about half a second; the Iranian aggregators that publish the free-market
/// توده are not reachable from here, so they come in through a URL template on the server instead.
/// </summary>
public sealed class ErApiFxRateProvider(HttpClient http, string urlTemplate, string sourceLabel,
    ILogger<ErApiFxRateProvider>? logger) : IFxRateProvider
{
    public const string HttpClientName = "orbit-fx";

    public string SourceLabel { get; } = string.IsNullOrWhiteSpace(sourceLabel) ? "open.er-api.com" : sourceLabel;

    public string? QuoteNote { get; private set; }

    public async Task<FxQuote?> GetAsync(string baseCode, CancellationToken ct = default)
    {
        if (!urlTemplate.Contains("{0}", StringComparison.Ordinal))
        {
            logger?.LogWarning("منبع نرخ ارز الگوی آدرس ندارد: {Template}", urlTemplate);
            return null;
        }

        try
        {
            using var response = await http.GetAsync(string.Format(CultureInfo.InvariantCulture, urlTemplate, baseCode),
                HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger?.LogWarning("منبع نرخ ارز پاسخ {Code} داد.", (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            if (!root.TryGetProperty("rates", out var rates) || rates.ValueKind != JsonValueKind.Object)
            {
                logger?.LogWarning("پاسخ منبع نرخ ارز بخش rates ندارد.");
                return null;
            }

            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in rates.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Number) continue;
                map[entry.Name.ToUpperInvariant()] = entry.Value.GetDecimal();
            }

            if (map.Count == 0) return null;

            var quoted = root.TryGetProperty("time_last_update_utc", out var stamp)
                         && DateTime.TryParse(stamp.GetString(), CultureInfo.InvariantCulture,
                              DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : (DateTime?)null;

            QuoteNote = quoted is { } q
                ? $"برچسب زمانی منبع: {q:yyyy-MM-dd HH:mm} UTC"
                : null;

            var effectiveBase = root.TryGetProperty("base_code", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString() ?? baseCode
                : baseCode;

            return new FxQuote(effectiveBase.ToUpperInvariant(), quoted, map);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("دریافت نرخ ارز زمانبر بود و لغو شد.");
            return null;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "منبع نرخ ارز در دسترس نبود.");
            return null;
        }
    }
}
