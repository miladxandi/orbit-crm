using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// Keeps the outbox moving without anybody pressing a button. Every pass takes its own scope, so an endpoint
/// added or revoked in Settings is seen on the next tick rather than whenever this service happened to start.
/// </summary>
public class WebhookDispatchWorker(IServiceScopeFactory scopeFactory, IConfiguration config,
    ILogger<WebhookDispatchWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Orbit:Integrations:Webhooks:Enabled", true))
        {
            logger.LogInformation("وب‌هوک خروجی غیرفعال است (Orbit:Integrations:Webhooks:Enabled).");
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
                await scope.ServiceProvider.GetRequiredService<WebhookDispatch>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A database blip must not take the host down; the next tick retries the same rows.
                logger.LogWarning(ex, "ارسال وب‌هوک با خطا روبرو شد.");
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
