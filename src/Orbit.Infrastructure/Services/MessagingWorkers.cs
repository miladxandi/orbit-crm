using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orbit.Infrastructure.Messaging;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Drains the outbound message queue: everything the operator composed that still sits at «در صف ارسال» gets
/// handed to sms.ir or Resend on the next tick, with the same retry ladder the on-demand path uses.
/// </summary>
/// <remarks>
/// The queue would drain without this worker too — every send asks for an immediate submission — but a
/// provider outage, a channel that was switched off, or a message scheduled for later all leave rows behind,
/// and a message that never moves is indistinguishable from one that was silently dropped.
/// </remarks>
public class MessageDispatchWorker(IServiceScopeFactory scopeFactory, IConfiguration config,
    ILogger<MessageDispatchWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Orbit:Integrations:Messaging:Enabled", true))
        {
            logger.LogInformation("ارسال خودکار پیام غیرفعال است (Orbit:Integrations:Messaging:Enabled).");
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
                var moved = await scope.ServiceProvider.GetRequiredService<MessageDispatch>()
                    .RunOnceAsync(stoppingToken);

                if (moved > 0) logger.LogInformation("صف پیام: {Count} پیام به سرویس سپرده شد.", moved);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A provider outage is the normal case here; the rows stay queued and the next tick retries.
                logger.LogWarning(ex, "ارسال خودکار پیام با خطا روبرو شد.");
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

/// <summary>
/// Polls sms.ir for delivery states. Not optional: the service exposes no status webhook and no callback
/// registration, so without this pass an SMS card would read «ارسال شد» forever, whether or not the handset
/// was ever switched on.
/// </summary>
/// <remarks>
/// A slower tick than the send queue on purpose. A delivery report takes minutes to appear at the carrier, and
/// every message is a separate request against a rate-limited API — polling harder buys nothing and risks the
/// 20 «درخواست تکراری» refusal for the sends that still need to go out.
/// </remarks>
public class SmsStatusWorker(IServiceScopeFactory scopeFactory, IConfiguration config,
    ILogger<SmsStatusWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Orbit:Integrations:Messaging:StatusPoll", true))
        {
            logger.LogInformation("گیری خودکار وضعیت پیامک غیرفعال است (Orbit:Integrations:Messaging:StatusPoll).");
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
                var changed = await scope.ServiceProvider.GetRequiredService<SmsStatusPoll>()
                    .PollAsync(stoppingToken);

                if (changed > 0) logger.LogInformation("وضعیت پیامک: {Count} پیام به‌روز شد.", changed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Unresolved rows are simply still there on the next tick; the host must not come down.
                logger.LogWarning(ex, "گیری وضعیت پیامک با خطا روبرو شد.");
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
