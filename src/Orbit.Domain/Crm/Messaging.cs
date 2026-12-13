using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// Messaging integration: the sms.ir line, the Resend sender, and everything that left through them.
/// Nothing here inherits <see cref="EntityBase"/>. These rows move on their own — a worker submits them,
/// a poll or a webhook advances them — so an audit entry per state change would bury the log, and a soft
/// deleted message that sms.ir is still reporting deliveries for is a lie. History is kept in
/// <see cref="OutboundMessageEvent"/> instead, which is append-only by construction.
/// </summary>
public class MessagingSettings
{
    public int Id { get; set; } = 1;

    // ----- sms.ir -----

    /// <summary>Master switch for SMS. Off makes the composer refuse and the status worker idle.</summary>
    public bool SmsEnabled { get; set; }

    [Required, StringLength(300)]
    public string SmsBaseUrl { get; set; } = DefaultSmsBaseUrl;

    /// <summary>
    /// The <c>X-API-KEY</c> from the sms.ir panel. Only a REST-API key activates a dedicated line, which is
    /// the mode this integration uses. Never returned by the API.
    /// </summary>
    [StringLength(500)]
    public string? SmsApiKey { get; set; }

    /// <summary>
    /// The dedicated line the key is bound to. sms.ir refuses a mismatch with status 101, so this is
    /// configured rather than discovered, even though <c>GET /v1/line</c> lists what the key owns.
    /// </summary>
    [StringLength(32)]
    public string? SmsLineNumber { get; set; }

    /// <summary>Last time the delivery-status worker looked at sms.ir.</summary>
    public DateTime? LastSmsStatusAtUtc { get; set; }

    // ----- Resend -----

    /// <summary>Master switch for email.</summary>
    public bool EmailEnabled { get; set; }

    [Required, StringLength(300)]
    public string EmailBaseUrl { get; set; } = DefaultEmailBaseUrl;

    /// <summary>The <c>re_…</c> key, sent as a bearer token. Never returned by the API.</summary>
    [StringLength(500)]
    public string? EmailApiKey { get; set; }

    /// <summary>Verified sender as Resend wants it: <c>Display Name &lt;mail@example.com&gt;</c>.</summary>
    [StringLength(200)]
    public string? EmailFrom { get; set; }

    [StringLength(200)]
    public string? EmailReplyTo { get; set; }

    /// <summary>
    /// Resend has no status API, so the webhook below is the only delivery feedback that exists.
    /// Orbit creates it through <c>POST /webhooks</c> and keeps the id so it can be re-pointed or removed.
    /// </summary>
    [StringLength(100)]
    public string? EmailWebhookId { get; set; }

    /// <summary>
    /// The <c>whsec_…</c> secret Resend hands back exactly once at creation. It is what lets the receiver
    /// verify the Svix signature, and it is never returned by the API.
    /// </summary>
    [StringLength(200)]
    public string? EmailWebhookSecret { get; set; }

    /// <summary>Absolute URL we registered, so the operator can see what the provider was told.</summary>
    [StringLength(500)]
    public string? EmailWebhookUrl { get; set; }

    /// <summary>Public base of this deployment, used to build the webhook URL above.</summary>
    [StringLength(500)]
    public string? PublicBaseUrl { get; set; }

    [StringLength(1000)]
    public string? LastError { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public const string DefaultSmsBaseUrl = "https://api.sms.ir";
    public const string DefaultEmailBaseUrl = "https://api.resend.com";

    /// <summary>sms.ir accepts at most a hundred mobiles per bulk call; larger sends split into packs.</summary>
    public const int SmsRecipientsPerPack = 100;

    /// <summary>Both providers are unusable, so nothing in the UI should offer a message.</summary>
    public bool IsIdle => !SmsEnabled && !EmailEnabled;
}

/// <summary>
/// One message to one recipient. The grain is per recipient on purpose: sms.ir returns a separate
/// messageId (and cost) per mobile inside one pack, and Resend reports one event stream per email id,
/// so delivery status has nowhere honest to live except a row of its own. A campaign is therefore N rows
/// sharing a <see cref="BatchId"/> and the same body, and the record card can show what actually happened
/// to each person rather than what the bulk call claimed overall.
/// </summary>
public class OutboundMessage : IOwned
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Rows created by the same submit action. Never null, so a single send is just a batch of one.</summary>
    public Guid BatchId { get; set; }

    public MessageChannel Channel { get; set; }

    public MessageState State { get; set; } = MessageState.Queued;

    /// <summary>Mobile in international form for SMS, address for email.</summary>
    [Required, StringLength(120)]
    public string Recipient { get; set; } = string.Empty;

    /// <summary>Name resolved from the CRM record at compose time, so history survives a rename.</summary>
    [StringLength(200)]
    public string? RecipientName { get; set; }

    /// <summary>Email only. Blank on SMS rows.</summary>
    [StringLength(300)]
    public string? Subject { get; set; }

    /// <summary>The SMS text, or the plain-text alternative of an email.</summary>
    [Required]
    public string Body { get; set; } = string.Empty;

    /// <summary>Email only: the HTML part the operator is allowed to write next to plain text.</summary>
    public string? Html { get; set; }

    /// <summary>The line used (SMS) or the From header (email), captured because settings change later.</summary>
    [StringLength(200)]
    public string? Sender { get; set; }

    /// <summary>sms.ir messageId or Resend email id. What every status lookup keys on.</summary>
    [StringLength(100)]
    public string? ProviderMessageId { get; set; }

    /// <summary>sms.ir packId, which is what <c>DELETE /v1/send/scheduled/{packId}</c> needs.</summary>
    [StringLength(100)]
    public string? ProviderBatchId { get; set; }

    /// <summary>Provider code kept verbatim: sms.ir deliveryState, or a hashed Resend event for the audit.</summary>
    public int? ProviderStateCode { get; set; }

    [StringLength(60)]
    public string? ProviderStateName { get; set; }

    /// <summary>Per-message price reported by sms.ir. Resend reports none.</summary>
    public decimal? Cost { get; set; }

    public DateTime? ScheduledAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? SubmittedAtUtc { get; set; }

    public DateTime? DeliveredAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    // ----- dispatch retry bookkeeping, same shape as the outbound webhook queue -----

    public int Attempts { get; set; }

    /// <summary>A Queued row is only picked up once this instant has passed.</summary>
    public DateTime NextAttemptAtUtc { get; set; }

    /// <summary>sms.ir status code or Resend error name, so a failure can be grouped without reading prose.</summary>
    [StringLength(60)]
    public string? LastErrorCode { get; set; }

    [StringLength(1000)]
    public string? LastError { get; set; }

    // ----- CRM links: the card query is "everything about this record", so all four are indexed -----

    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    /// <summary>Data scope rides on this, so a rep only ever sees their own messages.</summary>
    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    public Guid? CreatedById { get; set; }

    public User? CreatedBy { get; set; }

    /// <summary>
    /// The timeline entry this row drives. One entry per message, rewritten as the state advances, so the
    /// story on the card stays a single item that is always current instead of growing one per webhook.
    /// </summary>
    public Guid? ActivityId { get; set; }

    /// <summary>The row is invisible until the worker has a provider id to show for it.</summary>
    public bool IsWaiting => State == MessageState.Queued;
}

/// <summary>
/// Append-only status history for one message: every dispatch attempt, every sms.ir poll that changed
/// something, every signed Resend event. This is the log the user asked to see on the contact card —
/// <see cref="OutboundMessage.State"/> only ever holds the latest answer, and the interesting part of a
/// delivery is the sequence that got there.
/// </summary>
public class OutboundMessageEvent
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid MessageId { get; set; }

    public OutboundMessage? Message { get; set; }

    public MessageEventSource Source { get; set; }

    /// <summary>Unified state this report moved the row to.</summary>
    public MessageState State { get; set; }

    /// <summary>Provider event name verbatim: deliveryState label, or <c>email.bounced</c>.</summary>
    [Required, StringLength(60)]
    public string EventName { get; set; } = string.Empty;

    public int? ProviderStateCode { get; set; }

    /// <summary>Provider's own timestamp when it sends one; otherwise when Orbit learned of it.</summary>
    public DateTime OccurredAtUtc { get; set; }

    public DateTime ReceivedAtUtc { get; set; }

    /// <summary>Human readable one-liner for the card, in Persian.</summary>
    [StringLength(500)]
    public string? Detail { get; set; }

    /// <summary>
    /// Svix <c>svix-id</c> of a Resend push. Webhooks are delivered at least once and out of order, so this
    /// is the unique key that lets a re-delivery be dropped instead of double-counted. Null for polls.
    /// </summary>
    [StringLength(120)]
    public string? DedupKey { get; set; }

    /// <summary>Raw request or response body, kept for the same reason Telefonchy keeps its payloads.</summary>
    public string? Payload { get; set; }
}
