using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orbit.Infrastructure.Data;

namespace Orbit.Infrastructure.Fx;

/// <summary>
/// Refreshes the rate table on a timer for the workspaces that asked for it. Off unless
/// <c>WorkspaceSettings.RatesAutoRefresh</c> is on, because a feed that moves the rial changes every revenue
/// total in the workspace and that is an operator's decision, not a background default.
/// </summary>
public sealed class FxRateWorker(IServiceScopeFactory scopeFactory, IConfiguration config,
    ILogger<FxRateWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    /// <summary>Config floor: below this the free feed is polled harder than it republishes anyway.</summary>
    public const int MinRefreshMinutes = 5;

    public static int RefreshMinutesOf(IConfiguration config)
        => Math.Max(MinRefreshMinutes, config.GetValue("Orbit:Integrations:Fx:RefreshMinutes", 60));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Orbit:Integrations:Fx:Enabled", true))
        {
            logger.LogInformation("دریافت خودکار نرخ ارز غیرفعال است (Orbit:Integrations:Fx:Enabled).");
            return;
        }

        var minutes = RefreshMinutesOf(config);
        var every = TimeSpan.FromMinutes(minutes);

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();

                var wantsAuto = await db.WorkspaceSettings.AsNoTracking()
                    .Select(s => s.RatesAutoRefresh).FirstOrDefaultAsync(stoppingToken);

                if (wantsAuto && !AlreadyFresh(db, every))
                {
                    var result = await scope.ServiceProvider.GetRequiredService<FxRateSync>()
                        .RefreshAsync(stoppingToken);

                    if (!result.Ok) logger.LogWarning("به‌روزرسانی خودکار نرخ ارز: {Error}", result.Error);
                    else if (result.Changes.Count > 0)
                        logger.LogInformation("به‌روزرسانی خودکار نرخ ارز: {Count} ارز از {Source}.",
                            result.Changes.Count, result.Source);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // No feed is worth losing the host over; the next tick tries again.
                logger.LogWarning(ex, "به‌روزرسانی خودکار نرخ ارز با خطا روبرو شد.");
            }

            try
            {
                await Task.Delay(every, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// A manual «دریافت نرخ» just before a tick means the numbers are already current; fetching twice in a row
    /// only writes history rows that say the same thing.
    /// </summary>
    private bool AlreadyFresh(OrbitDbContext db, TimeSpan every)
    {
        try
        {
            var newest = db.CurrencyRates.AsNoTracking().Max(r => (DateTime?)r.FetchedAtUtc);
            return newest is { } at && DateTime.UtcNow - at < every;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "تازگی نرخ‌ها خوانده نشد؛ دریافت انجام می‌شود.");
            return false;
        }
    }
}
