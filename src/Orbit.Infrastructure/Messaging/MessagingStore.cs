using Microsoft.EntityFrameworkCore;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Messaging;

/// <summary>
/// The write path every messaging code path shares: the settings row, a state transition, and the timeline
/// entry that makes the transition visible on the record card.
/// </summary>
/// <remarks>
/// Centralising the transition is not decoration. A status poll, a signed webhook, a dispatch attempt and an
/// operator refresh all move the same row, and if each wrote its own history the four of them would disagree
/// about ordering, about which states are worth a log line, and about whether the card's timeline entry is
/// updated or duplicated.
/// </remarks>
public class MessagingStore(OrbitDbContext db)
{
    /// <summary>Rows the card shows newest-first, capped so a campaign of thousands stays renderable.</summary>
    public const int HistoryLimit = 40;

    /// <summary>Both providers are Iranian-adjacent enough that a slow answer is normal, not a bug.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    public static bool SmsReady(MessagingSettings? settings)
        => settings is { SmsEnabled: true } && !string.IsNullOrWhiteSpace(settings.SmsApiKey)
                                     && !string.IsNullOrWhiteSpace(settings.SmsLineNumber);

    public static bool EmailReady(MessagingSettings? settings)
        => settings is { EmailEnabled: true } && !string.IsNullOrWhiteSpace(settings.EmailApiKey)
                                      && !string.IsNullOrWhiteSpace(settings.EmailFrom);

    public static SmsIrCredentials SmsOf(MessagingSettings settings, TimeSpan? timeout = null)
        => new(settings.SmsBaseUrl, settings.SmsApiKey ?? string.Empty, settings.SmsLineNumber ?? string.Empty,
            timeout ?? DefaultTimeout);

    public static ResendCredentials EmailOf(MessagingSettings settings, TimeSpan? timeout = null)
        => new(settings.EmailBaseUrl, settings.EmailApiKey ?? string.Empty, settings.EmailFrom ?? string.Empty,
            settings.EmailReplyTo, timeout ?? DefaultTimeout);

    /// <summary>
    /// Why a channel is off, in the wording the composer shows. Ordered from the operator's most likely fix
    /// to the least, so the first line is almost always the one that matters.
    /// </summary>
    public static IReadOnlyList<string> Notices(MessagingSettings settings)
    {
        var list = new List<string>();

        if (!settings.SmsEnabled && !settings.EmailEnabled)
        {
            list.Add("ارسال پیام در تنظیمات فعال نشده است.");
            return list;
        }

        if (settings.SmsEnabled)
        {
            if (string.IsNullOrWhiteSpace(settings.SmsApiKey)) list.Add("کلید API پیامک وارد نشده است.");
            if (string.IsNullOrWhiteSpace(settings.SmsLineNumber)) list.Add("شماره خط پیامک وارد نشده است.");
        }

        if (settings.EmailEnabled)
        {
            if (string.IsNullOrWhiteSpace(settings.EmailApiKey)) list.Add("کلید API ایمیل وارد نشده است.");
            if (string.IsNullOrWhiteSpace(settings.EmailFrom)) list.Add("آدرس فرستنده ایمیل وارد نشده است.");
            if (string.IsNullOrWhiteSpace(settings.EmailWebhookSecret))
                list.Add("وب‌هوک وضعیت ایمیل هنوز ساخته نشده است؛ وضعیت تحویل ثبت نمی‌شود.");
        }

        return list;
    }

    public async Task<MessagingSettings> SettingsAsync(CancellationToken ct)
    {
        var settings = await db.MessagingSettings.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings is not null) return settings;

        settings = new MessagingSettings { Id = 1, UpdatedAtUtc = DateTime.UtcNow };
        db.MessagingSettings.Add(settings);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two requests racing on an empty workspace: the loser reads the winner's row.
            db.Entry(settings).State = EntityState.Detached;
            settings = await db.MessagingSettings.FirstAsync(s => s.Id == 1, ct);
        }

        return settings;
    }

    /// <summary>
    /// Moves a message to <paramref name="next"/> and records why. Returns false when the row already stood
    /// there, which is the common case on a poll: a hundred still-processing messages then cost no writes at
    /// all, and the delivery log keeps only the moments that actually happened.
    /// </summary>
    public async Task<bool> ApplyStateAsync(OutboundMessage message, MessageState next, MessageEventSource source,
        string eventName, int? providerStateCode = null, string? detail = null, DateTime? occurredAtUtc = null,
        string? dedupKey = null, string? payload = null, decimal? cost = null, string? lastError = null,
        string? lastErrorCode = null, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var changed = message.State != next;

        if (changed)
        {
            message.State = next;
            message.UpdatedAtUtc = now;

            if (next is MessageState.Submitted or MessageState.Scheduled && message.SubmittedAtUtc is null)
                message.SubmittedAtUtc = now;

            if (next is MessageState.Delivered or MessageState.Opened && message.DeliveredAtUtc is null)
                message.DeliveredAtUtc = occurredAtUtc ?? now;
        }

        // A repeat report can still carry information the first one did not: the cost, or a reason.
        if (cost is { } price) message.Cost = price;
        if (!string.IsNullOrWhiteSpace(lastError)) message.LastError = Trim(lastError, 1000);
        if (!string.IsNullOrWhiteSpace(lastErrorCode)) message.LastErrorCode = Trim(lastErrorCode, 60);
        if (providerStateCode is { } code) message.ProviderStateCode = code;

        if (!changed && string.IsNullOrWhiteSpace(dedupKey) && string.IsNullOrWhiteSpace(payload))
        {
            // Nothing moved and nothing new was reported. Still worth a save if a cost or error landed.
            return db.ChangeTracker.HasChanges();
        }

        if (dedupKey is not null && await db.OutboundMessageEvents.AnyAsync(e => e.DedupKey == dedupKey, ct))
            return false;

        db.OutboundMessageEvents.Add(new OutboundMessageEvent
        {
            MessageId = message.Id,
            Source = source,
            State = changed ? next : message.State,
            EventName = Trim(eventName, 60) ?? "status",
            ProviderStateCode = providerStateCode,
            Detail = Trim(detail, 500),
            OccurredAtUtc = occurredAtUtc ?? now,
            ReceivedAtUtc = now,
            DedupKey = Trim(dedupKey, 120),
            Payload = payload
        });

        if (changed) await SyncActivityAsync(message, now, ct);

        return changed;
    }

    /// <summary>
    /// Appends a dispatch note without moving the state — a retry, a refusal, a pack that was split. These
    /// belong on the card because «why did this not send» is the question the log exists to answer.
    /// </summary>
    public void AddNote(OutboundMessage message, MessageEventSource source, string eventName,
        string? detail = null, string? lastError = null, string? lastErrorCode = null, string? payload = null)
    {
        var now = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(lastError)) message.LastError = Trim(lastError, 1000);
        if (!string.IsNullOrWhiteSpace(lastErrorCode)) message.LastErrorCode = Trim(lastErrorCode, 60);
        message.UpdatedAtUtc = now;

        db.OutboundMessageEvents.Add(new OutboundMessageEvent
        {
            MessageId = message.Id,
            Source = source,
            State = message.State,
            EventName = Trim(eventName, 60) ?? "dispatch",
            Detail = Trim(detail, 500),
            OccurredAtUtc = now,
            ReceivedAtUtc = now,
            Payload = payload
        });
    }

    /// <summary>
    /// One timeline entry per message, rewritten as the state advances. A card that grew a new item for every
    /// webhook would bury the conversation under provider noise, and a rep scanning the timeline wants to see
    /// «پیامک به نگین — تحویل شد», not four lines about the same message.
    /// </summary>
    public async Task SyncActivityAsync(OutboundMessage message, DateTime now, CancellationToken ct)
    {
        var type = message.Channel == MessageChannel.Sms ? ActivityType.Sms : ActivityType.Email;
        var label = MessageStates.Label(message.State);
        var title = Trim($"{(message.Channel == MessageChannel.Sms ? "پیامک" : "ایمیل")} " +
                         $"{(string.IsNullOrWhiteSpace(message.RecipientName) ? message.Recipient : message.RecipientName)}" +
                         $" — {label}", 200) ?? "پیام";
        var body = Trim(MessageText.Excerpt(message.Body, 900), 4000);

        var metadata = new
        {
            messageId = message.Id,
            batchId = message.BatchId,
            channel = message.Channel.ToString(),
            state = message.State.ToString(),
            stateLabel = label,
            recipient = message.Recipient,
            providerMessageId = message.ProviderMessageId,
            providerState = message.ProviderStateName,
            deliveredAtUtc = message.DeliveredAtUtc
        };

        if (message.ActivityId is { } activityId)
        {
            var existing = await db.Activities.FirstOrDefaultAsync(a => a.Id == activityId, ct);
            if (existing is not null)
            {
                existing.Title = title;
                existing.Body = body;
                existing.OccurredAtUtc = message.CreatedAtUtc == default ? now : message.CreatedAtUtc;
                existing.MetadataJson = System.Text.Json.JsonSerializer.Serialize(metadata);
                return;
            }
        }

        var activity = Activity.Create(type, title,
            message.CreatedAtUtc == default ? now : message.CreatedAtUtc, message.CreatedById,
            body: body,
            leadId: message.LeadId,
            accountId: message.AccountId,
            contactId: message.ContactId,
            opportunityId: message.OpportunityId,
            metadata: metadata);

        db.Activities.Add(activity);

        // EntityBase hands out the id before the insert, so the message can point at its own timeline entry
        // without a round-trip: whatever save the caller was already doing covers both rows.
        message.ActivityId = activity.Id;
    }

    public static string? Trim(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var text = value.Trim();
        return text.Length <= max ? text : text[..max];
    }
}
