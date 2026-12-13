using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Messaging;

/// <summary>
/// Applies a signed Resend push to an outbound email.
/// </summary>
/// <remarks>
/// This is the only way Orbit ever learns what happened to an email: Resend has no status endpoint, no
/// <c>GET /emails/:id</c> that reports delivery, nothing to poll. The push is the entire feedback channel, so
/// the row on the customer's card moves here and nowhere else.
/// <para>
/// Three things follow from that. The signature is checked before anything is read, because the endpoint is
/// anonymous. Nothing is written when the signature fails, so an attacker cannot grow the delivery log. And a
/// forged, duplicate and unrecognised envelope all answer the same way — accepted, 200, a short reason —
/// because a receiver that distinguishes them is a probing target.
/// </para>
/// </remarks>
public class MessagingIngestor(OrbitDbContext db, MessagingStore store, IResendGateway email,
    ILogger<MessagingIngestor> logger) : IMessagingIngestor
{
    /// <summary>A provider payload is stored verbatim, so the raw size is capped rather than the parsed one.</summary>
    public const int MaxPayload = 60_000;

    /// <summary>Svix documents a five-minute clock skew window; wider than that is a replay.</summary>
    public static readonly TimeSpan SignatureTolerance = TimeSpan.FromMinutes(5);

    public async Task<MessageIngestResultDto> IngestEmailAsync(EmailWebhookEnvelope envelope,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(envelope.Payload)) return Refuse("بدنه وب‌هوک خالی است.");
        if (envelope.Payload.Length > MaxPayload) return Refuse("بدنه وب‌هوک از سقف مجاز بلندتر است.");

        var settings = await store.SettingsAsync(ct);

        // No secret means the receiver was never registered from this workspace. Every push is then unverifiable,
        // and an unverifiable status is worse than no status: it would look like the provider confirmed it.
        if (string.IsNullOrWhiteSpace(settings.EmailWebhookSecret))
        {
            logger.LogWarning("وب‌هوک ایمیل بدون کلید امضا دریافت شد");
            return Refuse("کلید امضای وب‌هوک در تنظیمات ثبت نشده است.");
        }

        if (!email.VerifyWebhook(settings.EmailWebhookSecret, envelope.SvixId, envelope.SvixTimestamp,
                envelope.SvixSignature, envelope.Payload, SignatureTolerance))
        {
            // Deliberately silent beyond the log: the reason cannot be told to the caller, and writing it to
            // LastError would let anybody on the internet decide what the settings screen displays.
            logger.LogWarning("امضای وب‌هوک ایمیل معتبر نبود از {Ip}", envelope.RemoteIp ?? "نامشخص");
            return Refuse("امضای وب‌هوک معتبر نیست.");
        }

        string? type;
        string? emailId;
        try
        {
            using var document = JsonDocument.Parse(envelope.Payload);
            var root = document.RootElement;
            type = JsonRead.String(root, "type") ?? JsonRead.String(root, "event");
            // Older payloads carry the send id as the top-level `id`; newer ones name it explicitly.
            emailId = JsonRead.String(root, "email_id") ?? JsonRead.String(root, "id");
        }
        catch (JsonException)
        {
            return Refuse("بدنه وب‌هوک ایمیل JSON معتبر نیست.");
        }

        if (string.IsNullOrWhiteSpace(type)) return Refuse("نام رویداد در بدنه وب‌هوک پیدا نشد.");

        // Svix guarantees at-least-once, so the same svix-id arrives repeatedly under load. The dedup key is
        // the delivery identity rather than the event content, otherwise a legitimate second event about the
        // same email (delivered, then opened) would be thrown away as a duplicate.
        var dedupKey = DedupKey(envelope.SvixId, type, emailId);
        if (dedupKey is not null && await db.OutboundMessageEvents.AnyAsync(e => e.DedupKey == dedupKey, ct))
            return new MessageIngestResultDto(true, true, null, null, "این رویداد قبلاً ثبت شده است.");

        if (string.IsNullOrWhiteSpace(emailId))
            return Refuse("شناسه ایمیل در بدنه وب‌هوک نیست؛ قابل انطباق با هیچ پیامی نیست.");

        var message = await db.OutboundMessages.FirstOrDefaultAsync(
            m => m.Channel == MessageChannel.Email && m.ProviderMessageId == emailId, ct);

        if (message is null)
        {
            // A signed event for an email this workspace did not send. Not an error — Resend keeps sending for
            // a while after a key is shared between environments — but there is no card to write on.
            logger.LogInformation("رویداد {Type} برای ایمیل ناشناخته {EmailId}", type, emailId);
            return Refuse("این ایمیل در سوابق فضای کاری پیدا نشد.");
        }

        var state = ResendEvents.ToState(type);
        var label = ResendEvents.Label(type);
        var now = DateTime.UtcNow;

        var changed = await store.ApplyStateAsync(message, state, MessageEventSource.EmailWebhook,
            EventName(type),
            detail: MessagingStore.Trim($"{label} · {MessageStates.Label(state)}", 500),
            occurredAtUtc: OccurredAtUtc(envelope.Payload) ?? now,
            dedupKey: dedupKey,
            payload: MessagingStore.Trim(envelope.Payload, MaxPayload),
            ct: ct);

        await db.SaveChangesAsync(ct);

        if (!changed) logger.LogDebug("رویداد {Type} وضعیت پیام {Id} را تغییر نداد", type, message.Id);

        return new MessageIngestResultDto(true, false, message.Id, message.State,
            changed ? null : "وضعیت این پیام از قبل همین بود.");
    }

    /// <summary>
    /// The event name as stored. Resend's dotted names are already short and stable; the prefix keeps them
    /// readable next to the dispatch and polling events in the same log.
    /// </summary>
    private static string EventName(string type) =>
        MessagingStore.Trim(type.StartsWith("email.") ? type[6..] : type, 60) ?? "email";

    private static string? DedupKey(string? svixId, string type, string? emailId)
    {
        if (!string.IsNullOrWhiteSpace(svixId)) return MessagingStore.Trim($"resend:{svixId}", 120);
        if (string.IsNullOrWhiteSpace(emailId)) return null;
        // Without the delivery id there is nothing unique per push, only per fact. Collapsing identical
        // (email, event) pairs loses a re-delivery but never invents one.
        return MessagingStore.Trim($"resend:{emailId}:{type}", 120);
    }

    /// <summary>
    /// Resend puts the moment in <c>created_at</c> (seconds) or <c>date</c> (ISO) depending on the event
    /// version. Whichever is present wins; a webhook that is hours late should not rewrite when the mailbox
    /// actually received the message.
    /// </summary>
    private static DateTime? OccurredAtUtc(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            if (JsonRead.Child(root, "created_at") is { } stamp)
            {
                var seconds = JsonRead.AsLong(stamp);
                if (seconds is not null) return MessageText.FromUnixFlexible(seconds);
            }

            if (JsonRead.String(root, "date") is { } iso) return MessageText.FromIso(iso);
        }
        catch (JsonException)
        {
            // Already parsed once for the type; a body that survives the first parse survives this one.
        }

        return null;
    }

    private static MessageIngestResultDto Refuse(string reason) => new(false, false, null, null, reason);
}
