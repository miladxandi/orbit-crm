using Orbit.Domain.Crm;

namespace Orbit.Application.Dtos;

/// <summary>
/// One event Orbit can push, with the wording the settings screen shows. The list comes from the server so a
/// receiver-facing contract is never duplicated (and never silently widened) in a page.
/// </summary>
public record WebhookEventOptionDto(string Name, string Caption, string Hint);

/// <summary>
/// A configured outbound URL. The secret itself is not here: like an API key it is returned once, when it is
/// created or rotated, and the list only carries enough to recognise it.
/// </summary>
public record WebhookEndpointDto(Guid Id, string Url, string? Description, bool IsActive,
    IReadOnlyList<string> Events, string SecretHint, DateTime CreatedAtUtc, DateTime? UpdatedAtUtc,
    DateTime? LastAttemptAtUtc, int PendingCount, int FailedCount, int DeadCount);

public class UpsertWebhookEndpointRequest
{
    public string Url { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Event names from <see cref="WebhookEventOptionDto"/>; unknown names are dropped server-side.</summary>
    public List<string> Events { get; set; } = [];
}

/// <summary>The one response that carries the signing key, so a receiver can be configured without a database read.</summary>
public record CreatedWebhookEndpointDto(WebhookEndpointDto Endpoint, string Secret);

/// <summary>One queued-or-delivered POST, as the delivery log shows it.</summary>
public record WebhookDeliveryDto(Guid Id, string Event, WebhookDeliveryStatus Status, int Attempts, int? ResponseCode,
    string? LastError, DateTime CreatedAtUtc, DateTime NextAttemptAtUtc, DateTime? SentAtUtc, string DedupKey,
    string Payload)
{
    public bool IsFinal => Status is WebhookDeliveryStatus.Sent or WebhookDeliveryStatus.Dead;
}
