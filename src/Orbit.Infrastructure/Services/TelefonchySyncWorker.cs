using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Keeps the phone history current without anybody pressing a button: call detail records, live operator
/// state, pending recordings and unfinished analyses, each on the schedule stored in the integration
/// settings. Every pass runs in its own scope because the settings may have changed between ticks.
/// </summary>
public class TelefonchySyncWorker(IServiceScopeFactory scopeFactory, IConfiguration config,
    ILogger<TelefonchySyncWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Orbit:Integrations:Telefonchy:AutoSync", true))
        {
            logger.LogInformation("همگام‌سازی خودکار تلفنچی غیرفعال است (Orbit:Integrations:Telefonchy:AutoSync).");
            return;
        }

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
                var written = await scope.ServiceProvider.GetRequiredService<TelefonchySync>()
                    .PullDueAsync(stoppingToken);

                if (written > 0) logger.LogInformation("همگام‌سازی تلفنچی: {Count} ضبط تماس به‌روز شد.", written);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A provider outage is normal here; the next tick picks it up, so the host must stay up.
                logger.LogWarning(ex, "همگام‌سازی تلفنچی با خطا روبرو شد.");
            }

            try
            {
                await Task.Delay(Tick, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
