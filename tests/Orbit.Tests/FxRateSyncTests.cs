using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Fx;
using Xunit;

namespace Orbit.Tests;

/// <summary>
/// Live rates, measured against the numbers open.er-api.com actually returned on 2026-12-08. Everything here is
/// what a refresh does to this workspace: the rebase onto the default currency, the history rows that explain it,
/// and the cases where nothing may move at all — a feed that is down, a currency it does not price, a source
/// nobody recognises, a caller who is not an administrator.
/// </summary>
public sealed class FxRateSyncTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private CrmHarness.FakeFeed Feed() => CrmHarness.FakeFeed.With(CrmHarness.UsdQuote());

    private async Task<Currency> RateOf(string code)
        => await _h.Db.Currencies.AsNoTracking().SingleAsync(c => c.Code == code);

    private Task<List<CurrencyRate>> History(string code)
        => _h.Db.CurrencyRates.AsNoTracking().Where(r => r.CurrencyCode == code)
            .OrderBy(r => r.FetchedAtUtc).ToListAsync();

    // ---------------------------------------------------------------- the refresh itself

    /// <summary>
    /// The feed is quoted in USD and the workspace thinks in IRR, so every number is rebased. IRR is the one
    /// currency that cannot move — it is the unit everything else is measured in.
    /// </summary>
    [Fact]
    public async Task a_refresh_rebases_every_currency_the_feed_prices()
    {
        var result = await _h.Fx(Feed()).RefreshAsync();

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Equal(5, result.Changes.Count);
        Assert.DoesNotContain(result.Changes, c => c.Code == "IRR");
        Assert.All(new[] { "USD", "EUR", "AED", "GBP", "CNY" },
            code => Assert.Contains(code, result.Changes.Select(c => c.Code)));

        // USD is a straight read of the feed; the rest are divided through it, so their exact value is checked
        // by round-tripping back to the table the feed published.
        var usd = result.Changes.Single(c => c.Code == "USD");
        Assert.Equal(1_855_090.788288m, usd.To);
        Assert.Equal(1_150_000m, usd.From);

        var eur = result.Changes.Single(c => c.Code == "EUR");
        Assert.True(Math.Abs(eur.To * 0.920296m - 1_855_090.788288m) < 1m,
            $"نرخ یورو با جدول منبع جور درنمی‌آید: {eur.To}");

        // The history and the money table are written in one save, so they can never disagree.
        Assert.Equal(5, await _h.Db.CurrencyRates.CountAsync());
        Assert.Equal(1_855_090.788288m, (await RateOf("USD")).ToDefaultRate);
        Assert.Equal(1m, (await RateOf("IRR")).ToDefaultRate);
        Assert.Equal("open.er-api.com (USD)", (await History("USD")).Single().Source);
    }

    /// <summary>A move of this size changes every revenue total in the workspace, so the result says so out loud.</summary>
    [Fact]
    public async Task a_big_move_is_reported_as_a_warning()
    {
        var result = await _h.Fx(Feed()).RefreshAsync();

        Assert.NotNull(result.Warning);
        Assert.Contains("٪", result.Warning);

        // The line names the currency that moved most, which on these numbers is CNY (+74 %), not the feed base.
        var loudest = result.Changes.OrderByDescending(c => Math.Abs(c.DeltaPercent)).First();
        Assert.True(Math.Abs(loudest.DeltaPercent) >= FxRefreshResult.LoudDeltaPercent);
        Assert.Contains(loudest.Code, result.Warning);
    }

    /// <summary>Running it twice on the same table writes nothing the second time — the button is idempotent.</summary>
    [Fact]
    public async Task a_second_refresh_with_the_same_numbers_moves_nothing()
    {
        var fx = _h.Fx(Feed());
        await fx.RefreshAsync();
        var stamp = (await History("USD")).Single().FetchedAtUtc;

        var again = await fx.RefreshAsync();

        Assert.True(again.Ok);
        Assert.Empty(again.Changes);
        Assert.Null(again.Warning);
        Assert.Equal(5, await _h.Db.CurrencyRates.CountAsync());
        Assert.Equal(stamp, (await History("USD")).Single().FetchedAtUtc);
    }

    /// <summary>Small drift still rewrites the rates, but stops short of the shouty line.</summary>
    [Fact]
    public async Task a_small_move_updates_without_the_warning()
    {
        var drifted = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = 1m, ["IRR"] = 1_873_641.696m, ["EUR"] = 0.9295m,
            ["AED"] = 3.709m, ["GBP"] = 0.7773m, ["CNY"] = 6.7465m
        };

        // Drift is measured from the live table, so the workspace is brought onto the standard feed first: against
        // the seeded placeholders this same quote is a +62 % move and the test would check the wrong thing.
        var fx = _h.Fx(Feed());
        await fx.RefreshAsync();

        var result = await _h.Fx(CrmHarness.FakeFeed.With(drifted)).RefreshAsync();

        Assert.True(result.Ok);
        Assert.Equal(5, result.Changes.Count);
        Assert.All(result.Changes, c => Assert.True(Math.Abs(c.DeltaPercent) < FxRefreshResult.LoudDeltaPercent));
        Assert.Null(result.Warning);
    }

    /// <summary>Nothing priced, nothing sent: the feed is never allowed to look like a rate of zero.</summary>
    [Fact]
    public async Task a_down_feed_changes_nothing_and_says_so()
    {
        var down = CrmHarness.FakeFeed.Down();
        var before = (await RateOf("USD")).ToDefaultRate;

        var result = await _h.Fx(down).RefreshAsync();

        Assert.False(result.Ok);
        Assert.Contains("گرفته نشد", result.Error);
        Assert.Equal(1, down.Calls);
        Assert.Equal(0, await _h.Db.CurrencyRates.CountAsync());
        Assert.Equal(before, (await RateOf("USD")).ToDefaultRate);
    }

    /// <summary>
    /// A currency the feed does not price keeps its last number and is named in the answer — a synchroniser must
    /// never read a stale rate as a fresh one.
    /// </summary>
    [Fact]
    public async Task a_currency_the_feed_lacks_is_reported_not_guessed()
    {
        await _h.Settings(_h.As("admin")).UpsertCurrencyAsync(new UpsertCurrencyRequest
        {
            Code = "TRY", Name = "لیر ترکی", Symbol = "₺", ToDefaultRate = 30m
        });

        var result = await _h.Fx(Feed()).RefreshAsync();

        Assert.True(result.Ok);
        Assert.Contains("TRY", result.Unpriced);
        Assert.Contains("TRY", result.Warning);
        Assert.Equal(30m, (await RateOf("TRY")).ToDefaultRate);

        // The only TRY row is the one the operator typed; the refresh added none.
        var rows = await History("TRY");
        Assert.Single(rows);
        Assert.Equal(FxRateProviders.Manual, rows[0].Source);
    }

    // ---------------------------------------------------------------- the settings surface

    /// <summary>An unrecognised source is refused before a request leaves the process.</summary>
    [Fact]
    public async Task an_unknown_source_is_refused()
    {
        var settings = _h.Settings(_h.As("admin"), Feed());

        var named = await Assert.ThrowsAsync<DomainRuleException>(() =>
            settings.UpdateRatesAsync(new UpdateRatesRequest { Source = "tgju" }));
        Assert.Contains("tgju", named.Message);

        // A URL without the base-currency placeholder would query the wrong market in silence.
        await Assert.ThrowsAsync<DomainRuleException>(() =>
            settings.UpdateRatesAsync(new UpdateRatesRequest { Source = "https://api.example.com/latest" }));
    }

    /// <summary>
    /// The stamp answers «when did these numbers last move» and the source answers «what wrote them», so after a
    /// hand-entered rate the two disagree on purpose: the configured feed still says where the next fetch comes from.
    /// </summary>
    [Fact]
    public async Task the_money_context_names_the_feed_that_wrote_the_numbers()
    {
        var settings = _h.Settings(_h.As("admin"), Feed());
        await settings.UpdateRatesAsync(new UpdateRatesRequest { Source = "er-api", AutoRefresh = true });

        var afterFetch = (await settings.RefreshRatesAsync()).Ok;
        Assert.True(afterFetch);

        var context = await settings.GetMoneyContextAsync();
        Assert.True(context.RatesAutoRefresh);
        Assert.Equal("er-api", context.RatesSourceConfigured);
        Assert.Equal("open.er-api.com (USD)", context.RatesSource);

        await settings.UpsertCurrencyAsync(new UpsertCurrencyRequest
        {
            Code = "USD", Name = "دلار آمریکا", ToDefaultRate = 1_900_000m
        });

        var manual = await settings.GetMoneyContextAsync();
        Assert.Equal(FxRateProviders.Manual, manual.RatesSource);
        Assert.Equal("er-api", manual.RatesSourceConfigured);
        Assert.Equal(1_900_000m, (await RateOf("USD")).ToDefaultRate);
        Assert.Equal(1_855_090.788288m,
            (await History("USD")).Single(r => r.Source == FxRateProviders.Manual).PreviousRate);
    }

    /// <summary>Rates move every money figure in the workspace, so the knob belongs to an administrator.</summary>
    [Fact]
    public async Task a_representative_cannot_move_the_rate_table()
    {
        var rep = _h.Settings(_h.As("jamie.rivera"), Feed());

        await Assert.ThrowsAsync<ForbiddenException>(() => rep.RefreshRatesAsync());
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            rep.UpdateRatesAsync(new UpdateRatesRequest { Source = "er-api", AutoRefresh = true }));
    }

    /// <summary>The cache the money converter reads is dropped with the table, or the UI keeps showing old totals.</summary>
    [Fact]
    public async Task the_refresh_invalidates_the_rate_table_the_formatter_reads()
    {
        var settings = _h.Settings(_h.As("admin"), Feed());
        var before = (await settings.GetMoneyContextAsync()).Currencies.Single(c => c.Code == "USD");

        await settings.RefreshRatesAsync();
        var after = (await settings.GetMoneyContextAsync()).Currencies.Single(c => c.Code == "USD");

        Assert.Equal(1_150_000m, before.ToDefaultRate);
        Assert.Equal(1_855_090.788288m, after.ToDefaultRate);
    }
}
