using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Common;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// Turns the entity changes of one save into queued outbound events. It runs in the same SaveChanges pass as the
/// audit trail, on purpose: a write that rolls back must not leave a phantom event behind, and an event must never
/// be queued for a row that was not persisted.
/// </summary>
public static class WebhookOutbox
{
    /// <summary>The JSON the receiver sees. camelCase, so the payload reads like the REST API it mirrors.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Queues every event this save produced for every endpoint that asked for it, and hands the same events to
    /// the operating system's event record. A failure here is a plumbing problem, never a reason to lose what the
    /// user just typed, so it is logged and swallowed.
    /// </summary>
    /// <returns>
    /// The records waiting for the OS log. The caller writes them once the save has come back, because a rolled
    /// back write must not leave an event behind in the system log either.
    /// </returns>
    public static IReadOnlyList<SystemEventEntry> Collect(OrbitDbContext db,
        IReadOnlyList<WebhookEndpoint> endpoints, ICurrentUser user, ILogger? logger = null,
        ISystemEventLog? systemLog = null)
    {
        // Without an endpoint the queue is empty, but the event log is not: a synchroniser attached to the OS
        // record gets every change whether or not anybody configured a webhook for it.
        if (endpoints.Count == 0 && systemLog?.Enabled != true) return [];

        try
        {
            return Queue(db, endpoints, user, systemLog);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "رویدادهای وب‌هوک از تغییرات این ذخیره‌سازی ساخته نشد.");
            return [];
        }
    }

    private static IReadOnlyList<SystemEventEntry> Queue(OrbitDbContext db,
        IReadOnlyList<WebhookEndpoint> endpoints, ICurrentUser user, ISystemEventLog? systemLog)
    {
        var now = DateTime.UtcNow;
        var records = new List<SystemEventEntry>();

        // Split once per save: the same CSV would otherwise be parsed for every changed row.
        var subs = endpoints
            .Select(x => (Endpoint: x, Events: x.Events.ToHashSet(StringComparer.Ordinal)))
            .ToList();

        var entries = db.ChangeTracker.Entries<EntityBase>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .ToList();

        foreach (var entry in entries)
        {
            // Soft deletion is bookkeeping, not a business event the receiver asked for.
            if (entry.State == EntityState.Modified && entry.IsDeletedNow()) continue;

            foreach (var (eventName, data) in EventsFor(entry))
            {
                var targets = subs.Where(s => s.Events.Contains(eventName)).ToList();

                // Serialised once: the digest below has to stay the same across every endpoint and every retry,
                // so it cannot include the delivery id, which is per endpoint.
                var dataJson = JsonSerializer.Serialize(data, Json);
                var dedup = DedupKey(eventName, entry.Entity, dataJson);
                var entityType = entry.Entity.GetType().Name;
                var entityId = entry.Entity.Id;
                using var document = JsonDocument.Parse(dataJson);
                var payloadRoot = document.RootElement.Clone();

                if (targets.Count == 0)
                {
                    if (systemLog?.Enabled == true)
                    {
                        // Nobody asked for this over HTTP, but the OS record still carries it. The id is a
                        // correlation key, not a delivery row: there is none until somebody subscribes.
                        var recordId = Guid.NewGuid();
                        records.Add(Queued(eventName, entityType, entityId, dedup, entry,
                            SystemEventLog.NoReceiver,
                            Envelope(recordId, entityType, entityId, eventName, payloadRoot, user, now), user, now,
                            recordId));
                    }

                    continue;
                }

                foreach (var (endpoint, _) in targets)
                {
                    var deliveryId = Guid.NewGuid();
                    var envelope = Envelope(deliveryId, entityType, entityId, eventName, payloadRoot, user, now);

                    db.WebhookDeliveries.Add(new WebhookDelivery
                    {
                        Id = deliveryId,
                        EndpointId = endpoint.Id,
                        Event = eventName,
                        Payload = envelope,
                        DedupKey = dedup,
                        Status = WebhookDeliveryStatus.Pending,
                        NextAttemptAtUtc = now,
                        CreatedAtUtc = now
                    });

                    if (systemLog?.Enabled == true)
                    {
                        records.Add(Queued(eventName, entityType, entityId, dedup, entry, endpoint.Url, envelope,
                            user, now, deliveryId));
                    }
                }
            }
        }

        return records;
    }

    /// <summary>
    /// The queued half of the record: the change as it will be handed over, before any receiver has answered.
    /// Field-level values ride along so a synchroniser reads the new data without diffing two snapshots.
    /// </summary>
    private static SystemEventEntry Queued(string eventName, string entityType, Guid entityId, string dedup,
        EntityEntry entry, string receiver, string payload, ICurrentUser user, DateTime now,
        Guid? deliveryId = null) =>
        new("queued", eventName, "crm.webhook.outbox", entityType, entityId, receiver, "POST", deliveryId, dedup,
            null, null, null, ChangedFields(entry), JsonNode.Parse(payload), user.UserId, user.DisplayName, now);

    /// <summary>Bookkeeping columns are not a business change; a synchroniser wants the fields a person edited.</summary>
    private static readonly string[] QuietFields =
    [
        nameof(EntityBase.Id), nameof(EntityBase.CreatedAtUtc), nameof(EntityBase.CreatedById),
        nameof(EntityBase.UpdatedAtUtc), nameof(EntityBase.UpdatedById), nameof(EntityBase.IsDeleted),
        nameof(EntityBase.DeletedAtUtc), nameof(EntityBase.DeletedById), "PasswordHash", "TokenHash", "Secret"
    ];

    private static JsonObject ChangedFields(EntityEntry entry)
    {
        var changed = new JsonObject();

        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (property.Metadata.IsPrimaryKey() || Array.IndexOf(QuietFields, name) >= 0) continue;

            if (entry.State == EntityState.Added)
            {
                if (property.CurrentValue is not null) changed[name] = Node(property.CurrentValue);
                continue;
            }

            if (!property.IsModified) continue;
            changed[name] = new JsonObject
            {
                ["from"] = Node(property.OriginalValue),
                ["to"] = Node(property.CurrentValue)
            };
        }

        return changed;
    }

    private static JsonNode? Node(object? value) => value is null ? null : JsonSerializer.SerializeToNode(value, Json);

    /// <summary>
    /// The allow-list. Anything outside it leaves the building, so a receiver never has to guess whether a new
    /// Orbit version can surprise it.
    /// </summary>
    private static IEnumerable<(string Event, object Data)> EventsFor(EntityEntry entry)
    {
        switch (entry.Entity)
        {
            case Lead lead:
                if (entry.State == EntityState.Added) yield return (WebhookEvents.LeadCreated, LeadData(lead));
                else if (entry.ChangedTo(nameof(Lead.Status), LeadStatus.Qualified))
                    yield return (WebhookEvents.LeadQualified, LeadData(lead));
                break;

            case Account account:
                if (entry.State == EntityState.Added) yield return (WebhookEvents.CustomerCreated, AccountData(account));
                break;

            case Contact contact:
                if (entry.State == EntityState.Added) yield return (WebhookEvents.ContactCreated, ContactData(contact));
                break;

            case Opportunity deal:
                if (entry.State == EntityState.Modified)
                {
                    if (entry.ChangedTo(nameof(Opportunity.Status), OpportunityStatus.Won))
                        yield return (WebhookEvents.DealWon, DealData(deal));
                    else if (entry.ChangedTo(nameof(Opportunity.Status), OpportunityStatus.Lost))
                        yield return (WebhookEvents.DealLost, DealData(deal));
                    else if (entry.Property(nameof(Opportunity.StageId)).IsModified)
                        yield return (WebhookEvents.DealStageMoved, DealData(deal, entry.Original<Guid>(nameof(Opportunity.StageId))));
                }
                break;

            case Call call:
                if (entry.ChangedTo(nameof(Call.Status), CallStatus.Completed)) yield return (WebhookEvents.CallCompleted, CallData(call));
                break;

            case TaskItem task:
                if (entry.ChangedTo(nameof(TaskItem.Status), TaskItemStatus.Completed)) yield return (WebhookEvents.TaskCompleted, TaskData(task));
                break;
        }
    }

    /// <summary>
    /// The documented envelope. <c>id</c> is the delivery, not the record: the record is in <c>entityId</c> and
    /// again in <c>data.id</c>, so a receiver can key its inbox on the delivery without confusing two events.
    /// </summary>
    private static string Envelope(Guid deliveryId, string entityType, Guid entityId, string eventName,
        JsonElement data, ICurrentUser user, DateTime now) =>
        JsonSerializer.Serialize(new
        {
            id = deliveryId,
            @event = eventName,
            entityType,
            entityId,
            occurredAtUtc = now,
            actor = new { id = user.UserId, name = user.DisplayName },
            data
        }, Json);

    /// <summary>
    /// event + record + a short digest of the changed fields. Sent as X-Orbit-Dedup so a receiver that gets the
    /// same POST twice keeps one. No unique index backs it: a record may legitimately change twice in a minute,
    /// and a webhook clash must never be able to fail the user's CRM write.
    /// </summary>
    internal static string DedupKey(string eventName, EntityBase entity, string dataJson)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataJson)));
        return $"{eventName}:{entity.GetType().Name}:{entity.Id}:{digest[..12].ToLowerInvariant()}";
    }

    // Scalars only: navigation properties are not loaded at this point and pulling them would mean a query per row.

    private static object LeadData(Lead x) => new
    {
        id = x.Id,
        fullName = x.FullName,
        type = x.Type.ToString(),
        companyName = x.CompanyName,
        jobTitle = x.JobTitle,
        email = x.Email,
        phone = x.Phone,
        city = x.City,
        channel = x.Channel,
        status = x.Status.ToString(),
        qualification = x.Qualification.ToString(),
        priority = x.Priority.ToString(),
        estimatedValue = x.EstimatedValue,
        currencyCode = x.CurrencyCode,
        ownerId = x.OwnerId,
        followUpAtUtc = x.FollowUpAtUtc,
        createdAtUtc = x.CreatedAtUtc
    };

    private static object AccountData(Account x) => new
    {
        id = x.Id,
        name = x.Name,
        type = x.Type.ToString(),
        status = x.Status.ToString(),
        industry = x.Industry,
        city = x.City,
        phone = x.Phone,
        email = x.Email,
        website = x.Website,
        ownerId = x.OwnerId,
        customerSinceUtc = x.CustomerSinceUtc,
        createdAtUtc = x.CreatedAtUtc
    };

    private static object ContactData(Contact x) => new
    {
        id = x.Id,
        firstName = x.FirstName,
        lastName = x.LastName,
        email = x.Email,
        phone = x.Phone,
        mobile = x.Mobile,
        city = x.City,
        ownerId = x.OwnerId,
        createdAtUtc = x.CreatedAtUtc
    };

    private static object DealData(Opportunity x, Guid? previousStageId = null) => new
    {
        id = x.Id,
        title = x.Title,
        accountId = x.AccountId,
        leadId = x.LeadId,
        stageId = x.StageId,
        previousStageId,
        status = x.Status.ToString(),
        ownerId = x.OwnerId,
        amount = x.Amount,
        currencyCode = x.CurrencyCode,
        probability = x.Probability,
        priority = x.Priority.ToString(),
        expectedCloseDateUtc = x.ExpectedCloseDateUtc,
        lostReason = x.LostReason,
        closedAtUtc = x.ClosedAtUtc,
        createdAtUtc = x.CreatedAtUtc
    };

    private static object CallData(Call x) => new
    {
        id = x.Id,
        purpose = x.Purpose,
        direction = x.Direction.ToString(),
        status = x.Status.ToString(),
        outcome = x.Outcome?.ToString(),
        durationMinutes = x.DurationMinutes,
        scheduledAtUtc = x.ScheduledAtUtc,
        completedAtUtc = x.CompletedAtUtc,
        followUpAtUtc = x.FollowUpAtUtc,
        leadId = x.LeadId,
        accountId = x.AccountId,
        contactId = x.ContactId,
        opportunityId = x.OpportunityId,
        ownerId = x.OwnerId,
        createdAtUtc = x.CreatedAtUtc
    };

    private static object TaskData(TaskItem x) => new
    {
        id = x.Id,
        title = x.Title,
        priority = x.Priority.ToString(),
        status = x.Status.ToString(),
        dueAtUtc = x.DueAtUtc,
        completedAtUtc = x.CompletedAtUtc,
        leadId = x.LeadId,
        accountId = x.AccountId,
        contactId = x.ContactId,
        opportunityId = x.OpportunityId,
        callId = x.CallId,
        ownerId = x.OwnerId,
        createdAtUtc = x.CreatedAtUtc
    };
}

internal static class WebhookEntryExtensions
{
    public static bool ChangedTo<T>(this EntityEntry entry, string property, T value) =>
        entry.State == EntityState.Modified && entry.Property(property).IsModified &&
        Equals(entry.Property(property).CurrentValue, value);

    /// <summary>The value the row held before this save, which is what a receiver wants to diff against.</summary>
    public static T? Original<T>(this EntityEntry entry, string property) where T : struct =>
        entry.Property(property).OriginalValue as T?;

    public static bool IsDeletedNow(this EntityEntry entry) =>
        entry.Property(nameof(EntityBase.IsDeleted)).CurrentValue as bool? == true;
}
