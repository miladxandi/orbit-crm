using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Orbit.Application.Dtos;
using Orbit.Domain.Crm;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Domain.Common;

namespace Orbit.Infrastructure;

/// <summary>
/// Currency conversion against the stored rate table. Rates are cached briefly
/// because every list row and every chart needs them.
/// </summary>
public class MoneyConverter(OrbitDbContext db, IMemoryCache cache) : IMoneyConverter
{
    private const string CacheKey = "orbit:currencies";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    public string DefaultCurrencyCode => Load().DefaultCode;

    private sealed record RateTable(string DefaultCode, Dictionary<string, CurrencyDto> Currencies);

    private RateTable Load()
    {
        return cache.GetOrCreate(CacheKey, entry =>
        {
            entry.SlidingExpiration = Lifetime;

            var defaultCode = db.WorkspaceSettings.AsNoTracking()
                              .Select(s => s.DefaultCurrencyCode)
                              .FirstOrDefault() ?? Currencies.Default;

            // The newest row per code is provenance only: Currency.ToDefaultRate stays the one number every
            // host multiplies by, so a missing or stale history row can never move a total on its own.
            var newest = NewestRates(db);

            var map = db.Currencies.AsNoTracking()
                .Where(c => c.IsActive)
                .ToDictionary(c => c.Code, c =>
                {
                    newest.TryGetValue(c.Code, out var rate);
                    return new CurrencyDto(c.Code, c.Name, c.Symbol, c.ToDefaultRate, c.MinorUnits, c.IsDefault,
                        c.IsActive, c.SortOrder, rate?.Source, rate?.FetchedAtUtc);
                });

            if (!map.TryGetValue(defaultCode, out var target))
            {
                target = new CurrencyDto(defaultCode, defaultCode, string.Empty, 1m, 0, true, true, 0);
                map[defaultCode] = target;
            }

            return new RateTable(defaultCode, map);
        })!;
    }

    /// <summary>
    /// One row per currency: the last time its rate was written, by a fetch or by hand. Bounded by how often
    /// rates actually change, so the whole set is cheap to read once and cache with the table.
    /// </summary>
    internal static Dictionary<string, CurrencyRate> NewestRates(OrbitDbContext db)
    {
        var rows = db.CurrencyRates.AsNoTracking()
            .Where(r => !db.CurrencyRates.Any(n => n.CurrencyCode == r.CurrencyCode
                && n.FetchedAtUtc > r.FetchedAtUtc))
            .ToList();

        var map = new Dictionary<string, CurrencyRate>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!map.TryGetValue(row.CurrencyCode, out var kept) || row.FetchedAtUtc >= kept.FetchedAtUtc)
                map[row.CurrencyCode] = row;
        }

        return map;
    }

    public CurrencyDto? Find(string code) => Load().Currencies.GetValueOrDefault(code);

    public decimal ToDefault(decimal amount, string currencyCode)
    {
        var currency = Find(currencyCode);
        return currency is null ? amount : amount * currency.ToDefaultRate;
    }

    public decimal ToDefaultWeighted(decimal amount, int probability, string currencyCode)
        => Math.Round(ToDefault(amount, currencyCode) * probability / 100m, 2, MidpointRounding.AwayFromZero);

    public decimal Convert(decimal amount, string fromCode, string toCode)
    {
        if (string.Equals(fromCode, toCode, StringComparison.OrdinalIgnoreCase)) return amount;
        var from = Find(fromCode) ?? throw new BusinessRuleException($"ارز {fromCode} تعریف نشده است.");
        var to = Find(toCode) ?? throw new BusinessRuleException($"ارز {toCode} تعریف نشده است.");
        if (to.ToDefaultRate == 0m)
            throw new BusinessRuleException($"نرخ ارز {toCode} تنظیم نشده است.");
        return amount * from.ToDefaultRate / to.ToDefaultRate;
    }

    public static void InvalidateRates(IMemoryCache cache) => cache.Remove(CacheKey);
}
