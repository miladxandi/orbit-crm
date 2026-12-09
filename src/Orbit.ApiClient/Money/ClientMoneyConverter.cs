using Microsoft.Extensions.Logging;
using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Money;

/// <summary>
/// Currency conversion done on the client from the rate table the API returns at
/// <c>api/settings/money</c>. Lists, charts and kanban cards need converted amounts while rendering, and a
/// round trip per row is absurd; the arithmetic mirrors <c>Orbit.Infrastructure.MoneyConverter</c> exactly
/// so a figure reads the same whichever host drew it.
/// </summary>
/// <remarks>
/// Scoped, like the session whose token it loads the table with: a shared static cache would show one
/// workspace's rates to another. A host that keeps its <see cref="Auth.ITokenStore"/> in a custom store
/// may re-register this type with any lifetime that matches its own login flow.
/// </remarks>
public sealed class ClientMoneyConverter : IMoneyConverter
{
    private const string MoneyPath = "api/settings/money";

    private static readonly StringComparer CodeComparer = StringComparer.OrdinalIgnoreCase;

    private readonly IServiceProvider _services;
    private readonly OrbitClientOptions _options;
    private readonly ILogger<ClientMoneyConverter>? _log;
    private readonly SemaphoreSlim _load = new(1, 1);

    private volatile RateTable _rates;

    public ClientMoneyConverter(IServiceProvider services, OrbitClientOptions options,
        ILogger<ClientMoneyConverter>? log = null)
    {
        _services = services;
        _options = options;
        _log = log;
        _rates = RateTable.Fallback(options.DefaultCurrencyCode);
    }

    /// <summary>Workspace default currency; the configured fallback until the first table arrives.</summary>
    public string DefaultCurrencyCode => _rates.DefaultCode;

    /// <summary>True once <c>api/settings/money</c> has answered.</summary>
    public bool IsLoaded => _rates.Loaded;

    /// <summary>When the server produced the table, for a "rates updated" footnote in the UI.</summary>
    public DateTime? RatesUpdatedAtUtc => _rates.UpdatedAtUtc;

    /// <summary>What wrote the newest rate: a feed host or «دستی». Null before the first table arrives.</summary>
    public string? RatesSource => _rates.Source;

    /// <summary>The feed the workspace is configured to read next, for the settings screen.</summary>
    public string? RatesSourceConfigured => _rates.ConfiguredSource;

    /// <summary>Whether the server-side worker is allowed to move these numbers on its own.</summary>
    public bool RatesAutoRefresh => _rates.AutoRefresh;

    public CurrencyDto? Find(string code)
    {
        if (!_rates.Loaded) PrefetchOnce();

        return _rates.Currencies.GetValueOrDefault(code);
    }

    public decimal ToDefault(decimal amount, string currencyCode)
    {
        var currency = Find(currencyCode);
        return currency is null ? amount : amount * currency.ToDefaultRate;
    }

    public decimal ToDefaultWeighted(decimal amount, int probability, string currencyCode)
        => Math.Round(ToDefault(amount, currencyCode) * probability / 100m, 2, MidpointRounding.AwayFromZero);

    public decimal Convert(decimal amount, string fromCode, string toCode)
    {
        if (CodeComparer.Equals(fromCode, toCode)) return amount;

        var from = Find(fromCode) ?? throw new InvalidOperationException($"ارز {fromCode} تعریف نشده است.");
        var to = Find(toCode) ?? throw new InvalidOperationException($"ارز {toCode} تعریف نشده است.");
        if (to.ToDefaultRate == 0m) throw new InvalidOperationException($"نرخ ارز {toCode} تنظیم نشده است.");

        return amount * from.ToDefaultRate / to.ToDefaultRate;
    }

    /// <summary>Loads the rate table now. Call after sign-in and after editing a currency.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var api = _services.GetService(typeof(OrbitHttpClient)) as OrbitHttpClient
                  ?? throw new InvalidOperationException(
                      "OrbitHttpClient is not registered; call AddOrbitApiClient first.");

        var context = await api.GetAsync<MoneyContextDto>(MoneyPath, ct);
        _rates = RateTable.From(context);
    }

    /// <summary>Loads once; later calls are free. Preferred entry point for pages.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_rates.Loaded) return;

        await _load.WaitAsync(ct);
        try
        {
            if (_rates.Loaded) return;
            await RefreshAsync(ct);
        }
        finally
        {
            _load.Release();
        }
    }

    /// <summary>
    /// Non-blocking warm-up for the first synchronous render: the caller gets the fallback answer now and
    /// the real rates on the next repaint. Nothing ever blocks a UI thread.
    /// </summary>
    private void PrefetchOnce()
    {
        if (_rates.Loaded || Volatile.Read(ref _prefetching) != 0) return;

        Volatile.Write(ref _prefetching, 1);
        _ = Task.Run(async () =>
        {
            try
            {
                await EnsureLoadedAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log?.LogWarning(ex, "Currency rates could not be loaded");
            }
            finally
            {
                Volatile.Write(ref _prefetching, 0);
            }
        });
    }

    private int _prefetching;

    private sealed record RateTable(string DefaultCode, Dictionary<string, CurrencyDto> Currencies,
        bool Loaded, DateTime? UpdatedAtUtc, string? Source = null, bool AutoRefresh = false,
        string? ConfiguredSource = null)
    {
        public static RateTable Fallback(string defaultCode)
            => new(defaultCode, new Dictionary<string, CurrencyDto>(CodeComparer), false, null);

        public static RateTable From(MoneyContextDto context)
        {
            var map = new Dictionary<string, CurrencyDto>(CodeComparer);

            foreach (var currency in context.Currencies)
                if (currency.IsActive) map[currency.Code] = currency;

            // Same guard the server uses: the default must exist in the table or conversions break.
            if (!map.TryGetValue(context.DefaultCurrencyCode, out var target))
            {
                target = new CurrencyDto(context.DefaultCurrencyCode, context.DefaultCurrencyCode,
                    string.Empty, 1m, 0, true, true, 0);
                map[context.DefaultCurrencyCode] = target;
            }

            return new RateTable(context.DefaultCurrencyCode, map, true, context.RatesUpdatedAtUtc,
                context.RatesSource, context.RatesAutoRefresh, context.RatesSourceConfigured);
        }
    }
}
