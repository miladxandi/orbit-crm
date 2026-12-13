using System.ComponentModel.DataAnnotations;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Application.Dtos;

/// <summary>
/// What the settings screens show about the two messaging providers. Both keys are write-only: a value goes
/// in on save and only a hint comes back, so a leaked response can never carry a usable credential.
/// </summary>
public record MessagingStatusDto(
    bool SmsEnabled,
    bool HasSmsApiKey,
    string? SmsApiKeyHint,
    string SmsBaseUrl,
    string? SmsLineNumber,
    DateTime? LastSmsStatusAtUtc,
    bool EmailEnabled,
    bool HasEmailApiKey,
    string? EmailApiKeyHint,
    string EmailBaseUrl,
    string? EmailFrom,
    string? EmailReplyTo,
    string? EmailWebhookId,
    string? EmailWebhookUrl,
    bool HasEmailWebhookSecret,
    string? EmailWebhookSecretHint,
    string? PublicBaseUrl,
    string? LastError,
    DateTime UpdatedAtUtc);

/// <summary>
/// Enough for a composer to disable itself and say why, without exposing any credential material. The
/// settings screen uses <see cref="MessagingStatusDto"/> instead; this one is for a representative's card.
/// </summary>
public record MessagingAvailabilityDto(
    bool SmsReady,
    bool EmailReady,
    string? SmsLineNumber,
    string? EmailFrom,
    IReadOnlyList<string> Notices);

public class UpdateMessagingSettingsRequest
{
    public bool SmsEnabled { get; set; }

    [Required, StringLength(300)]
    public string SmsBaseUrl { get; set; } = MessagingSettings.DefaultSmsBaseUrl;

    /// <summary>Null or blank keeps the stored key; a value replaces it.</summary>
    [StringLength(500)]
    public string? SmsApiKey { get; set; }

    /// <summary>The dedicated line the key sends from. Blank clears it.</summary>
    [StringLength(32)]
    public string? SmsLineNumber { get; set; }

    public bool EmailEnabled { get; set; }

    [Required, StringLength(300)]
    public string EmailBaseUrl { get; set; } = MessagingSettings.DefaultEmailBaseUrl;

    /// <summary>Null or blank keeps the stored key; a value replaces it.</summary>
    [StringLength(500)]
    public string? EmailApiKey { get; set; }

    [StringLength(200)]
    public string? EmailFrom { get; set; }

    [StringLength(200)]
    public string? EmailReplyTo { get; set; }

    /// <summary>Where Orbit is reachable, used to build the Resend webhook URL.</summary>
    [StringLength(500)]
    public string? PublicBaseUrl { get; set; }

    /// <summary>Asks the server to (re)create the Resend webhook and register the URL for it.</summary>
    public bool SyncEmailWebhook { get; set; }
}

/// <summary>
/// The outcome of a provider round-trip the operator asked for. Kept to one shape for both services so the
/// settings screen renders one result component. <see cref="Details"/> is what the provider actually gave
/// back: the lines a key owns, or the domains that are verified for sending.
/// </summary>
public record MessagingTestResultDto(
    bool Ok,
    string Message,
    /// <summary>sms.ir status code or Resend error name, when the provider answered at all.</summary>
    string? Code,
    IReadOnlyList<string> Details,
    string? Error);

/// <summary>
/// One message to one recipient, in the shape a record card or a history list renders. The state label comes
/// from the server because the wording is part of the product, not of the client.
/// </summary>
public record OutboundMessageDto(
    Guid Id,
    Guid BatchId,
    MessageChannel Channel,
    MessageState State,
    string StateLabel,
    string Recipient,
    string? RecipientName,
    string? Subject,
    /// <summary>Truncated here; the detail request carries the whole text.</summary>
    string Excerpt,
    string? Sender,
    string? ProviderMessageId,
    string? ProviderBatchId,
    int? ProviderStateCode,
    string? ProviderStateName,
    decimal? Cost,
    int SegmentCount,
    int CharacterCount,
    DateTime CreatedAtUtc,
    DateTime? ScheduledAtUtc,
    DateTime? SubmittedAtUtc,
    DateTime? DeliveredAtUtc,
    DateTime UpdatedAtUtc,
    int Attempts,
    string? LastErrorCode,
    string? LastError,
    Guid? LeadId,
    Guid? AccountId,
    string? AccountName,
    Guid? ContactId,
    string? ContactName,
    Guid? OpportunityId,
    Guid OwnerId,
    string? OwnerName,
    Guid? CreatedById,
    string? CreatedByName,
    int EventCount)
{
    /// <summary>Nothing more will be learned about this row, so the UI stops offering a refresh.</summary>
    public bool IsFinal => MessageStates.IsFinal(State);
}

/// <summary>One line of the delivery log the user asked to see on the contact card.</summary>
public record OutboundMessageEventDto(
    Guid Id,
    MessageEventSource Source,
    MessageState State,
    string StateLabel,
    string EventName,
    int? ProviderStateCode,
    DateTime OccurredAtUtc,
    DateTime ReceivedAtUtc,
    string? Detail);

/// <summary>Full row: the real body and HTML, plus every status report in order.</summary>
public record OutboundMessageDetailDto(
    OutboundMessageDto Message,
    string Body,
    string? Html,
    IReadOnlyList<OutboundMessageEventDto> Events);

/// <summary>
/// Composing a message. <see cref="To"/> is optional because a composer opened from a record card defaults to
/// that record's own number or address; typing one overrides it.
/// </summary>
public class SendMessageRequest
{
    public MessageChannel Channel { get; set; } = MessageChannel.Sms;

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    /// <summary>Mobile or address used instead of what the record carries.</summary>
    [StringLength(120)]
    public string? To { get; set; }

    /// <summary>Email only.</summary>
    [StringLength(300)]
    public string? Subject { get; set; }

    /// <summary>
    /// The text as written. Blank lines between paragraphs are preserved exactly: a provider that collapses
    /// them turns a four-paragraph message into one unreadable block on a phone.
    /// </summary>
    [Required(ErrorMessage = "متن پیام را وارد کنید.")]
    public string Body { get; set; } = string.Empty;

    /// <summary>Email only, and only for an operator who wants to write markup next to plain text.</summary>
    public string? Html { get; set; }

    /// <summary>
    /// Omitted means send now. sms.ir only accepts a schedule between one hour and one year ahead, and a
    /// scheduled send still lands on the record card once the provider releases it.
    /// </summary>
    public DateTime? ScheduledAtUtc { get; set; }
}

/// <summary>
/// A campaign: one body, many recipients. Every addressed record contributes its own number or address and
/// gets its own row, so a person who was never reached is visible instead of hidden inside a bulk result.
/// </summary>
public class SendBulkMessageRequest
{
    public MessageChannel Channel { get; set; } = MessageChannel.Sms;

    [Required(ErrorMessage = "متن پیام را وارد کنید.")]
    public string Body { get; set; } = string.Empty;

    [StringLength(300)]
    public string? Subject { get; set; }

    public string? Html { get; set; }

    public DateTime? ScheduledAtUtc { get; set; }

    public List<Guid> LeadIds { get; set; } = [];

    public List<Guid> AccountIds { get; set; } = [];

    public List<Guid> ContactIds { get; set; } = [];

    public List<Guid> OpportunityIds { get; set; } = [];

    /// <summary>Bare addresses for a list typed straight into the composer.</summary>
    public List<string> Recipients { get; set; } = [];
}

/// <summary>
/// What a send produced. <see cref="Rejected"/> counts the recipients that never became a row — an unknown
/// record, a person with no number, a duplicate address — and why.
/// </summary>
public record SendMessageResultDto(
    Guid BatchId,
    IReadOnlyList<OutboundMessageDto> Messages,
    IReadOnlyList<string> Rejected,
    int SentImmediately,
    int Scheduled,
    decimal? EstimatedCost);

/// <summary>What the composer shows before anything is written to the database.</summary>
public record MessagePreviewDto(
    int Recipients,
    int CharacterCount,
    /// <summary>Parts the provider will bill, after paragraph normalization.</summary>
    int SegmentCount,
    string NormalizedBody,
    string? Warning);

public class MessageFilters : ListQuery
{
    public MessageChannel? Channel { get; set; }

    public MessageState? State { get; set; }

    /// <summary>History tab: everything that is no longer moving.</summary>
    public bool OnlyFinal { get; set; }

    /// <summary>Open tab: queued, submitted or still waiting on a provider report.</summary>
    public bool OnlyOpen { get; set; }

    public Guid? BatchId { get; set; }

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    public DateTime? FromUtc { get; set; }

    public DateTime? ToUtc { get; set; }
}

/// <summary>Per-tab counters next to the filters, so a rep can see what still needs attention.</summary>
public record MessageCountersDto(int Total, int Queued, int Submitted, int Delivered, int Undeliverable,
    int Failed, decimal? TotalCost);

/// <summary>
/// A Resend push, handed over exactly as it arrived. The signature can only be checked against the raw
/// bytes, so the body travels as a string rather than a bound model.
/// </summary>
public record EmailWebhookEnvelope(
    string Payload,
    string? SvixId,
    string? SvixTimestamp,
    string? SvixSignature,
    string? RemoteIp);

/// <summary>
/// What Orbit did with one push. A forged or unrecognised envelope answers the same way a duplicate does —
/// 200 with a reason — because a webhook receiver that leaks which signatures parsed is a probing target.
/// </summary>
public record MessageIngestResultDto(
    bool Accepted,
    bool Duplicate,
    Guid? MessageId,
    MessageState? State,
    string? Reason);
