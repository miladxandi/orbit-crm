using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Messaging;

/// <summary>
/// Hands queued rows to the providers. One class serves both the immediate send a user waits on and the
/// worker that picks up anything left behind, so a message can only ever be submitted one way.
/// </summary>
/// <remarks>
/// Retrying is the interesting part, and the two providers are opposite. Resend accepts an
/// <c>Idempotency-Key</c>, so a send whose response never arrived can be repeated harmlessly. sms.ir accepts
/// nothing of the kind: repeating a request that may have been read costs the customer a second message and
/// the workspace credit with it. So a lost transport is retried for email and failed for SMS, and the reason
/// is written on the row rather than guessed at later.
/// </remarks>
public class MessageDispatch(OrbitDbContext db, MessagingStore store, ISmsIrGateway sms, IResendGateway email,
    ILogger<MessageDispatch> logger)
{
    public const int BatchSize = 25;
    public const int MaxAttempts = 4;

    /// <summary>Four chances spread across a workday: long enough for a credit top-up to land, short enough to notice.</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];

    /// <summary>Worker entry: everything due, one provider group at a time.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var settings = await store.SettingsAsync(ct);
        var now = DateTime.UtcNow;

        var rows = await db.OutboundMessages
            .Where(m => m.State == MessageState.Queued && m.NextAttemptAtUtc <= now)
            .OrderBy(m => m.NextAttemptAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (rows.Count == 0) return 0;
        return await SubmitAsync(rows, settings, ct);
    }

    /// <summary>Service entry: the rows a user just composed, sent before the request returns.</summary>
    public async Task<int> SubmitBatchAsync(Guid batchId, CancellationToken ct)
    {
        var settings = await store.SettingsAsync(ct);
        var rows = await db.OutboundMessages
            .Where(m => m.BatchId == batchId && m.State == MessageState.Queued)
            .ToListAsync(ct);

        return rows.Count == 0 ? 0 : await SubmitAsync(rows, settings, ct);
    }

    private async Task<int> SubmitAsync(List<OutboundMessage> rows, MessagingSettings settings,
        CancellationToken ct)
    {
        var groups = rows
            .GroupBy(m => (m.Channel, m.BatchId, m.Sender, m.ScheduledAtUtc, m.Subject, m.Body, m.Html))
            .ToList();

        var sent = 0;

        foreach (var group in groups)
        {
            var members = group.ToList();
            try
            {
                sent += group.Key.Channel switch
                {
                    MessageChannel.Sms => await SendSmsAsync(members, settings, ct),
                    _ => await SendEmailAsync(members, settings, ct)
                };
            }
            catch (Exception ex) when (ex is not SmsIrApiException and not ResendApiException)
            {
                // A bug must not leave a row queued forever, and must not stop the rest of the batch either.
                logger.LogError(ex, "خطای غیرمنتظره در ارسال پیامک/ایمیل {Batch}", group.Key.BatchId);
                foreach (var row in members)
                    store.AddNote(row, MessageEventSource.Dispatch, "dispatch.error",
                        lastError: ex.Message, lastErrorCode: ex.GetType().Name);
                Schedule(members, exhausted: members.All(m => m.Attempts >= MaxAttempts));
            }
        }

        await db.SaveChangesAsync(ct);
        return sent;
    }

    private async Task<int> SendSmsAsync(List<OutboundMessage> members, MessagingSettings settings,
        CancellationToken ct)
    {
        if (!MessagingStore.SmsReady(settings)) return Refuse(members, "پیامک فعال نیست یا خط آن تنظیم نشده است.");

        var cred = MessagingStore.SmsOf(settings);
        var text = members[0].Body;
        var scheduled = members[0].ScheduledAtUtc;

        if (scheduled is { } at && (at <= DateTime.UtcNow || (at - DateTime.UtcNow).TotalDays > 365))
            return Refuse(members, "زمان ارسال باید بین یک ساعت تا یک سال آینده باشد.");

        var sent = 0;

        // The provider caps a pack at a hundred numbers, so a campaign is split rather than refused.
        foreach (var chunk in Split(members, MessagingSettings.SmsRecipientsPerPack))
        {
            var mobiles = chunk.Select(m => m.Recipient).ToList();

            try
            {
                var receipt = await sms.SendBulkAsync(cred, text, mobiles, scheduled, ct);
                sent += Accept(chunk, receipt, scheduled);
            }
            catch (SmsIrApiException ex)
            {
                if (ex.TransportLost)
                {
                    // The pack may exist on their side with a number we will never learn. Asking again could
                    // send it twice, so this is left for a human holding the provider's own send log.
                    foreach (var row in chunk)
                    {
                        row.State = MessageState.Failed;
                        row.UpdatedAtUtc = DateTime.UtcNow;
                        store.AddNote(row, MessageEventSource.Dispatch, "dispatch.unknown",
                            detail: "پاسخ provider نرسید؛ پیش از ارسال مجدد، فهرست ارسال‌های پیامک را بررسی کنید.",
                            lastError: ex.Message, lastErrorCode: "transport");
                    }

                    continue;
                }

                if (Retryable(ex))
                {
                    foreach (var row in chunk)
                        store.AddNote(row, MessageEventSource.Dispatch, "dispatch.retry",
                            detail: ex.Message, lastError: ex.Message, lastErrorCode: ex.Status.ToString());

                    Schedule(chunk, exhausted: chunk.All(m => m.Attempts + 1 >= MaxAttempts));
                    continue;
                }

                foreach (var row in chunk)
                {
                    row.State = MessageState.Failed;
                    row.UpdatedAtUtc = DateTime.UtcNow;
                    store.AddNote(row, MessageEventSource.Dispatch, "dispatch.refused",
                        detail: ex.Message, lastError: ex.Message, lastErrorCode: ex.Status.ToString());
                }
            }
        }

        return sent;
    }

    /// <summary>
    /// Folds a pack receipt back onto its rows. <c>messageIds</c> is aligned with the numbers that were sent,
    /// and a null means that one number was rejected while the rest of the pack went out — a bulk call
    /// succeeds overall, so per-recipient truth only exists in this array.
    /// </summary>
    private int Accept(List<OutboundMessage> chunk, SmsBulkReceipt receipt, DateTime? scheduled)
    {
        var now = DateTime.UtcNow;
        var accepted = 0;
        var release = scheduled is { } at && at > now ? at : (DateTime?)null;
        var state = release is null ? MessageState.Submitted : MessageState.Scheduled;

        for (var i = 0; i < chunk.Count; i++)
        {
            var row = chunk[i];
            var messageId = i < receipt.MessageIds.Count ? receipt.MessageIds[i] : null;

            row.ProviderBatchId = receipt.PackId;
            row.SubmittedAtUtc = now;
            row.UpdatedAtUtc = now;
            row.Attempts++;

            // A pack price is for the whole chunk; the status poll replaces it with the exact figure.
            if (receipt.Cost is { } cost && chunk.Count > 0)
                row.Cost = Math.Round(cost / chunk.Count, 4, MidpointRounding.AwayFromZero);

            switch (messageId)
            {
                case null:
                    row.State = MessageState.Failed;
                    row.LastErrorCode = "104";
                    row.LastError = "شماره یا متن این پیام از طرف اپراتور رد شد.";
                    store.AddNote(row, MessageEventSource.Dispatch, "pack.rejected",
                        detail: "شماره نامعتبر یا متن بیش از حد بلند.", payload: receipt.PackId);
                    continue;
                case 0:
                    row.State = MessageState.Undeliverable;
                    row.ProviderStateCode = (int)SmsIrDeliveryState.Blacklisted;
                    row.ProviderStateName = MessageStates.Label(SmsIrDeliveryState.Blacklisted);
                    row.DeliveredAtUtc = now;
                    store.AddNote(row, MessageEventSource.Dispatch, "pack.blacklisted",
                        detail: "شماره در لیست سیاه ملی است.", payload: receipt.PackId);
                    continue;
            }

            row.ProviderMessageId = messageId.Value.ToString();
            row.State = state;
            row.LastError = null;
            row.LastErrorCode = null;
            store.AddNote(row, MessageEventSource.Dispatch,
                state == MessageState.Scheduled ? "pack.scheduled" : "pack.sent",
                detail: state == MessageState.Scheduled
                    ? $"بسته نزد اپراتور برای ساعت {release:yyyy-MM-dd HH:mm} (UTC) زمان‌بندی شد."
                    : "بسته نزد اپراتور پذیرفته شد.",
                payload: receipt.PackId);
            accepted++;
        }

        return accepted;
    }

    private async Task<int> SendEmailAsync(List<OutboundMessage> members, MessagingSettings settings,
        CancellationToken ct)
    {
        if (!MessagingStore.EmailReady(settings)) return Refuse(members, "ارسال ایمیل فعال نیست یا فرستنده آن تنظیم نشده است.");

        var cred = MessagingStore.EmailOf(settings);
        var now = DateTime.UtcNow;
        var scheduled = members[0].ScheduledAtUtc;

        // Resend can schedule, but a hold of our own is what the worker already understands and it keeps the
        // row revisable until the moment arrives, so a campaign that was cancelled in between never goes out.
        if (scheduled is { } at && at > now) return Hold(members, at);

        var sent = 0;

        // One call per recipient, because one row per recipient is what makes a delivery failure attributable.
        // Resend can accept fifty addresses in a single message, but then the whole campaign shares one status.
        foreach (var row in members)
        {
            try
            {
                var receipt = await email.SendAsync(cred, [row.Recipient], row.Subject ?? string.Empty,
                    row.Body, row.Html, idempotencyKey: row.Id.ToString("N"), ct);

                row.ProviderMessageId = receipt.Id;
                row.SubmittedAtUtc = now;
                row.UpdatedAtUtc = now;
                row.State = MessageState.Submitted;
                row.Attempts++;
                row.LastError = null;
                row.LastErrorCode = null;
                store.AddNote(row, MessageEventSource.Dispatch, "email.accepted",
                    detail: "ایمیل نزد سرویس ایمیل در صف قرار گرفت.");
                sent++;
            }
            catch (ResendApiException ex)
            {
                // An idempotency key is what the row's own identity is, so a lost answer is safe to repeat.
                if (ex.TransportLost || ex.IsRateLimited || (ex.StatusCode >= 500 && ex.StatusCode < 600))
                {
                    store.AddNote(row, MessageEventSource.Dispatch, "dispatch.retry", detail: ex.Message,
                        lastError: ex.Message, lastErrorCode: ex.Name ?? ex.StatusCode.ToString());
                    Schedule([row], exhausted: row.Attempts + 1 >= MaxAttempts);
                    continue;
                }

                row.State = ex.IsRecipientProblem ? MessageState.Undeliverable : MessageState.Failed;
                row.UpdatedAtUtc = DateTime.UtcNow;
                store.AddNote(row, MessageEventSource.Dispatch, "dispatch.refused", detail: ex.Message,
                    lastError: ex.Message, lastErrorCode: ex.Name ?? ex.StatusCode.ToString());
            }
        }

        return sent;
    }

    /// <summary>
    /// Keeps an email queued until its moment. The state stays <see cref="MessageState.Queued"/> on purpose:
    /// «زمان‌بندی‌شده» is reserved for a schedule the provider itself is holding, which is what an sms.ir pack
    /// is and what a Resend message parked in our own queue is not.
    /// </summary>
    private int Hold(List<OutboundMessage> members, DateTime at)
    {
        var now = DateTime.UtcNow;
        foreach (var row in members)
        {
            row.NextAttemptAtUtc = at;
            row.UpdatedAtUtc = now;
            store.AddNote(row, MessageEventSource.Dispatch, "email.hold",
                detail: $"ارسال برای {at:yyyy-MM-dd HH:mm} (UTC) زمان‌بندی شده است.");
        }

        return 0;
    }

    /// <summary>
    /// A channel that is switched off is a configuration state, not a failed attempt: the row has not been
    /// offered to anyone yet, so it keeps zero attempts and simply waits for the next pass, the same way an
    /// outbound webhook refuses to count a blocked URL against its retries.
    /// </summary>
    private int Refuse(List<OutboundMessage> members, string reason)
    {
        var now = DateTime.UtcNow;
        foreach (var row in members)
        {
            row.UpdatedAtUtc = now;
            row.LastError = reason;
            row.LastErrorCode = "config";
            // Not final: turning the channel back on should let the queued message go out.
            row.NextAttemptAtUtc = now + TimeSpan.FromMinutes(10);
            store.AddNote(row, MessageEventSource.Dispatch, "dispatch.hold", detail: reason);
        }

        return 0;
    }

    private static bool Retryable(SmsIrApiException ex) =>
        ex.IsAccountBlocked || ex.IsRateLimited || ex.Status is 0 or 12 || ex.Status >= 500;

    private static void Schedule(List<OutboundMessage> members, bool exhausted)
    {
        var now = DateTime.UtcNow;
        foreach (var row in members)
        {
            row.Attempts++;
            if (exhausted)
            {
                row.State = MessageState.Failed;
                row.UpdatedAtUtc = now;
                continue;
            }

            row.NextAttemptAtUtc = now + Backoff[Math.Min(Math.Max(row.Attempts - 1, 0), Backoff.Count - 1)];
            row.UpdatedAtUtc = now;
        }
    }

    private static List<List<OutboundMessage>> Split(List<OutboundMessage> members, int size)
    {
        var chunks = new List<List<OutboundMessage>>();
        for (var i = 0; i < members.Count; i += size)
            chunks.Add(members.GetRange(i, Math.Min(size, members.Count - i)));
        return chunks;
    }
}
