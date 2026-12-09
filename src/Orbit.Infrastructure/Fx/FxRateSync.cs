using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Fx;

/// <summary>One currency whose effective rate moved during a refresh.</summary>
public sealed record FxRateChange(string Code, decimal From, decimal To)
{
    /// <summary>Percent the number moved, for the warning line under the button.</summary>
    public decimal DeltaPercent => From <= 0m ? 0m : Math.Round((To - From) / From * 100m, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// What a refresh did. Carried back to the settings screen instead of being logged and forgotten: the operator
/// is about to see every deal total in the workspace change, so they get the list first.
/// </summary>
public sealed record FxRefreshResult(
    bool Ok,
    string Source,
    DateTime FetchedAtUtc,
    IReadOnlyList<FxRateChange> Changes,
    IReadOnlyList<string> Unpriced,
    string? Error,
    string? Warning)
{
    /// <summary>A number has to move by more than this before the result says so out loud.</summary>
    public const decimal LoudDeltaPercent = 15m;

    public static FxRefreshResult Failed(string error)
        => new(false, string.Empty, DateTime.UtcNow, [], [], error, null);
}

/// <summary>
/// Reads a rate feed and makes it the workspace rates: one <see cref="CurrencyRate"/> row per number that moved
/// (the history) plus the mirrored <see cref="Currency.ToDefaultRate"/> the whole app already reads. Both halves
/// are written in one save, so the history and the money table can never disagree.
/// </summary>
public sealed class FxRateSync(OrbitDbContext db, IHttpClientFactory httpFactory, IMemoryCache cache,
    ILogger<FxRateSync>? logger = null, IFxRateProvider? provider = null, ILoggerFactory? loggerFactory = null)
{
    /// <summary>
    /// The feed is quoted against a world currency; the workspace default is usually IRR, so a USD base is the
    /// one assumption that holds for every deployment. A feed that refuses it still works: the map is read for
    /// whatever it returned.
    /// </summary>
    public const string FeedBase = "USD";

    public async Task<FxRefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        var settings = await db.WorkspaceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        var defaultCode = (settings?.DefaultCurrencyCode is { Length: > 0 } d)
            ? d.ToUpperInvariant()
            : Currencies.Default;

        var (label, template) = FxRateProviders.Resolve(settings?.RatesSource);
        if (template is null)
            return FxRefreshResult.Failed(
                $"منبع نرخ ارز «{label}» شناخته‌شده نیست. یا همان er-api را بگذارید یا یک آدرس کامل با جای‌نهاد ارز پایه.");

        // Built per call, from the stored source: an operator who repoints the feed gets it on the next press,
        // without a restart. The injected provider is the test seam.
        var feed = provider ?? new ErApiFxRateProvider(
            httpFactory.CreateClient(ErApiFxRateProvider.HttpClientName), template, label,
            loggerFactory?.CreateLogger<ErApiFxRateProvider>());

        var quote = await feed.GetAsync(FeedBase, ct);
        if (quote is null)
        {
            logger?.LogWarning("نرخ ارز از {Source} گرفته نشد.", label);
            return FxRefreshResult.Failed($"نرخ ارز از {label} گرفته نشد. این‌بار چیزی تغییر نکرد.");
        }

        if (!quote.UnitsPerBase.ContainsKey(defaultCode))
            return FxRefreshResult.Failed(
                $"{label} ارز پیش‌فرض فضای کاری ({defaultCode}) را ندارد؛ منبع را در تنظیمات عوض کنید.");

        var currencies = await db.Currencies.Where(c => c.IsActive).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var source = $"{feed.SourceLabel} ({quote.BaseCode})";
        var changes = new List<FxRateChange>();
        var unpriced = new List<string>();

        foreach (var currency in currencies)
        {
            var code = currency.Code.ToUpperInvariant();
            var next = code == defaultCode ? 1m : quote.ToDefaultRate(code, defaultCode);

            if (next is null)
            {
                unpriced.Add(code);
                continue;
            }

            // Rounding on a rate near 1 (the default currency itself) would otherwise look like a change.
            if (Math.Abs(next.Value - currency.ToDefaultRate) <= 0.00000001m) continue;

            changes.Add(new FxRateChange(code, currency.ToDefaultRate, next.Value));
            db.CurrencyRates.Add(new CurrencyRate
            {
                CurrencyCode = code,
                ToDefaultRate = next.Value,
                PreviousRate = currency.ToDefaultRate,
                Source = source,
                SourceNote = BuildNote(quote, now),
                FetchedAtUtc = now
            });
            currency.ToDefaultRate = next.Value;
        }

        if (changes.Count == 0)
        {
            return new FxRefreshResult(true, source, now, [], unpriced, null,
                unpriced.Count == 0 ? null : "این ارزها در منبع پیدا نشدند: " + string.Join("، ", unpriced));
        }

        await db.SaveChangesAsync(ct);
        MoneyConverter.InvalidateRates(cache);

        var loudest = changes.OrderByDescending(c => Math.Abs(c.DeltaPercent)).First();
        logger?.LogInformation("نرخ ارز از {Source} به‌روزرسانی شد: {Count} ارز.", source, changes.Count);

        // Two things the operator has to hear: the table just moved under every total in the workspace, and the
        // currencies the feed could not price are exactly the ones that did *not* move. Silent on that half, a
        // partial refresh reads like a completed one.
        var notes = new List<string>();
        if (Math.Abs(loudest.DeltaPercent) >= FxRefreshResult.LoudDeltaPercent)
            notes.Add($"{loudest.Code} تا {loudest.DeltaPercent.ToString("+0.##;-0.##", System.Globalization.CultureInfo.InvariantCulture)}٪ جابه‌جا شد؛ همهٔ جمع‌ها و نمودارها از این پس با این نرخ محاسبه می‌شوند.");
        if (unpriced.Count > 0) notes.Add("این ارزها در منبع پیدا نشدند: " + string.Join("، ", unpriced));

        return new FxRefreshResult(true, source, now, changes, unpriced, null,
            notes.Count == 0 ? null : string.Join(" ", notes));
    }

    /// <summary>
    /// Records a rate an operator typed in. Same table, so «آخرین به‌روزرسانی» and the history read mean one
    /// thing: the newest row is what the money table is using, whoever produced it.
    /// </summary>
    public static CurrencyRate ManualRow(string code, decimal? previous, decimal next, string? note = null)
        => new()
        {
            CurrencyCode = code,
            ToDefaultRate = next,
            PreviousRate = previous is { } before && before != next ? before : null,
            Source = FxRateProviders.Manual,
            SourceNote = note,
            FetchedAtUtc = DateTime.UtcNow
        };

    /// <summary>
    /// Invariant culture: this string is stored in <c>CurrencyRate.SourceNote</c> next to the word UTC, and under a
    /// Persian server profile a plain date format would write the Solar year there and disagree with its own label.
    /// </summary>
    private static string BuildNote(FxQuote quote, DateTime now)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var read = $"خوانده‌شده {now.ToString("yyyy-MM-dd HH:mm", culture)} UTC";

        return quote.QuotedAtUtc is { } q
            ? $"زمان نرخِ منبع {q.ToString("yyyy-MM-dd HH:mm", culture)} UTC · {read}"
            : read;
    }
}
