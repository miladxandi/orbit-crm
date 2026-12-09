using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;

namespace Orbit.Domain.Crm;

/// <summary>
/// The event names Orbit can push out. An integration subscribes to a subset of these; nothing else is
/// ever emitted, so a receiver can switch on the string without expecting a surprise value.
/// </summary>
public static class WebhookEvents
{
    public const string LeadCreated = "lead.created";
    public const string LeadQualified = "lead.qualified";
    public const string CustomerCreated = "customer.created";
    public const string ContactCreated = "contact.created";
    public const string DealStageMoved = "deal.stage_moved";
    public const string DealWon = "deal.won";
    public const string DealLost = "deal.lost";
    public const string CallCompleted = "call.completed";
    public const string TaskCompleted = "task.completed";

    /// <summary>Not a CRM change: what the «تست ارسال» button enqueues so a new URL can be verified.</summary>
    public const string Ping = "ping";

    public static readonly string[] Subscribable =
    [
        LeadCreated, LeadQualified, CustomerCreated, ContactCreated,
        DealStageMoved, DealWon, DealLost, CallCompleted, TaskCompleted
    ];

    public static bool IsKnown(string name) =>
        name == Ping || Array.IndexOf(Subscribable, name) >= 0;

    public static string Join(IEnumerable<string> names) =>
        string.Join(',', names.Where(IsKnown).Distinct().OrderBy(n => n, StringComparer.Ordinal));

    public static List<string> Split(string? csv) => string.IsNullOrWhiteSpace(csv)
        ? []
        : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsKnown).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
}

/// <summary>How far a single delivery attempt got.</summary>
public enum WebhookDeliveryStatus
{
    /// <summary>Queued, waiting for its <see cref="WebhookDelivery.NextAttemptAtUtc"/>.</summary>
    Pending = 1,

    /// <summary>The receiver answered 2xx. Terminal.</summary>
    Sent = 2,

    /// <summary>Timed out, refused the connection or answered 4xx/5xx — retried until it turns Dead.</summary>
    Failed = 3,

    /// <summary>Ran out of retries. Kept so an operator can see what the receiver never got.</summary>
    Dead = 4
}

/// <summary>
/// One external URL that wants CRM events, plus which of them. Configuration, not CRM data: it is
/// auditable (a new outbound pipe is worth a trail) but its secret never appears in an audit diff.
/// </summary>
public class WebhookEndpoint : EntityBase, IDisplayable
{
    /// <summary>Full https target. Validated on save and again before every send.</summary>
    [Required, StringLength(500)]
    public string Url { get; set; } = string.Empty;

    /// <summary>HMAC-SHA256 key for the X-Orbit-Signature header. Shown to the operator, never in a diff.</summary>
    [Required, StringLength(128)]
    public string Secret { get; set; } = string.Empty;

    [StringLength(300)]
    public string? Description { get; set; }

    /// <summary>Off keeps the row and its history but stops queueing new events for this URL.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Comma-separated <see cref="WebhookEvents"/> names this URL subscribed to.</summary>
    [StringLength(500)]
    public string EventsCsv { get; set; } = string.Empty;

    public string DisplayName => Url;

    public List<string> Events => WebhookEvents.Split(EventsCsv);
}

/// <summary>
/// One queued-or-delivered POST. Deliberately not an <see cref="EntityBase"/>: this is machine traffic
/// that can reach thousands of rows, so it is never soft deleted and never written into the audit log.
/// </summary>
public class WebhookDelivery
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid EndpointId { get; set; }

    public WebhookEndpoint? Endpoint { get; set; }

    [Required, StringLength(60)]
    public string Event { get; set; } = string.Empty;

    /// <summary>The exact JSON body sent (and the bytes the signature was taken over).</summary>
    [Required]
    public string Payload { get; set; } = string.Empty;

    /// <summary>
    /// Stable identity of this event for one endpoint: event name, record id and a short hash of the body.
    /// Sent as X-Orbit-Dedup so a receiver that got the same POST twice can drop the second one.
    /// </summary>
    [Required, StringLength(160)]
    public string DedupKey { get; set; } = string.Empty;

    public WebhookDeliveryStatus Status { get; set; } = WebhookDeliveryStatus.Pending;

    public int Attempts { get; set; }

    /// <summary>Retry schedule; a Pending row is only picked up once this instant has passed.</summary>
    public DateTime NextAttemptAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? SentAtUtc { get; set; }

    /// <summary>HTTP status of the last attempt, when the receiver answered at all.</summary>
    public int? ResponseCode { get; set; }

    [StringLength(500)]
    public string? LastError { get; set; }
}
