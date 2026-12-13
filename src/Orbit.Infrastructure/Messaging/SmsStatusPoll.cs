using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Messaging;

/// <summary>
/// Pulls delivery states from sms.ir. This exists because the service has no way to push them: there is no
/// status webhook, no callback registration and no inbound queue, so <c>GET /v1/send/{messageId}</c> is the
/// only place an answer about a handset ever appears. Without this worker an SMS card would read «ارسال شد»
/// forever, whether or not the phone was switched on.
/// </summary>
public class SmsStatusPoll(OrbitDbContext db, MessagingStore store, ISmsIrGateway sms,
    ILogger<SmsStatusPoll> logger)
{
    /// <summary>One number is one request, so a pass is kept small enough to finish inside a tick.</summary>
    public const int BatchSize = 40;

    /// <summary>
    /// A message still unresolved after this long is reported as undeliverable rather than polled forever:
    /// an unanswered status is operationally the same as a failed one, and the row has to stop moving
    /// eventually or the queue never drains.
    /// </summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    /// <summary>Worker entry. Returns how many rows changed state.</summary>
    public async Task<int> PollAsync(CancellationToken ct)
    {
        var settings = await store.SettingsAsync(ct);
        if (!MessagingStore.SmsReady(settings)) return 0;

        var now = DateTime.UtcNow;

        var rows = await db.OutboundMessages
            .Where(m => m.Channel == MessageChannel.Sms
                        && m.ProviderMessageId != null
                        && (m.State == MessageState.Submitted || m.State == MessageState.Pending
                            || m.State == MessageState.Scheduled))
            .OrderBy(m => m.SubmittedAtUtc ?? m.CreatedAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (rows.Count == 0)
        {
            settings.LastSmsStatusAtUtc = now;
            await db.SaveChangesAsync(ct);
            return 0;
        }

        var cred = MessagingStore.SmsOf(settings);
        var changed = 0;

        foreach (var row in rows)
        {
            try
            {
                changed += await ApplyAsync(row, cred, now, ct) ? 1 : 0;
            }
            catch (SmsIrApiException ex)
            {
                // A key that stopped working must not fail every row in the batch; the settings screen is
                // where that is visible, and LastError is where the next pass will still find it.
                logger.LogWarning(ex, "خواندن وضعیت پیامک {Id} ممکن نشد", row.Id);
                settings.LastError = MessagingStore.Trim(ex.Message, 1000);
                break;
            }
        }

        settings.LastSmsStatusAtUtc = now;
        await db.SaveChangesAsync(ct);
        return changed;
    }

    /// <summary>Service entry: the «بررسی مجدد» button, which has to work even before the worker's next tick.</summary>
    public async Task<bool> RefreshAsync(OutboundMessage row, MessagingSettings settings, CancellationToken ct)
    {
        if (!MessagingStore.SmsReady(settings))
            throw new DomainRuleException("کلید یا خط پیامک در تنظیمات کامل نشده است.");

        var changed = await ApplyAsync(row, MessagingStore.SmsOf(settings), DateTime.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        return changed;
    }

    private async Task<bool> ApplyAsync(OutboundMessage row, SmsIrCredentials cred, DateTime now,
        CancellationToken ct)
    {
        // A pack the operator scheduled for later has nothing to report yet; asking early would only turn a
        // truthful «زمان‌بندی‌شده» into a premature «ارسال شد».
        if (row.State == MessageState.Scheduled && row.ScheduledAtUtc is { } release && release > now)
            return false;

        if (row.SubmittedAtUtc is { } at && at < now - GiveUpAfter)
        {
            return await store.ApplyStateAsync(row, MessageState.Undeliverable, MessageEventSource.SmsStatus,
                "delivery.timeout",
                detail: "اپراتور در مهلت مقرر وضعیت این پیام را گزارش نکرد.",
                occurredAtUtc: now, ct: ct);
        }

        if (!long.TryParse(row.ProviderMessageId, out var messageId)) return false;

        var status = await sms.GetMessageStatusAsync(cred, messageId, ct);
        if (status is null)
        {
            // The provider no longer knows this message. Say so once rather than looping forever.
            return await store.ApplyStateAsync(row, MessageState.Undeliverable, MessageEventSource.SmsStatus,
                "delivery.gone", detail: "این پیام در سوابق اپراتور پیدا نشد.", occurredAtUtc: now, ct: ct);
        }

        var label = MessageStates.Label((SmsIrDeliveryState?)status.DeliveryState);
        row.ProviderStateName = label;

        return await store.ApplyStateAsync(row, MessageStates.FromSmsDelivery(status.DeliveryState),
            MessageEventSource.SmsStatus,
            status.DeliveryState is { } code ? $"delivery.{code}" : "delivery.unknown",
            providerStateCode: status.DeliveryState,
            detail: label,
            occurredAtUtc: status.DeliveredAtUtc ?? now,
            cost: status.Cost,
            ct: ct);
    }
}
