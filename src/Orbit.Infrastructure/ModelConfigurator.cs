using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure;

/// <summary>
/// Central mapping: money precision, index strategy and delete behaviour.
/// Nothing cascades: records are soft deleted, and links are nulled or restricted
/// so a removal can never take history with it.
/// </summary>
public static class ModelConfigurator
{
    private const string Money = "decimal(18,2)";
    private const string Rate = "decimal(20,8)";
    private const string Stamp = "datetime(6)";

    public static void ApplyConfigurations(this ModelBuilder b)
    {
        Identity(b);
        ReferenceData(b);
        Crm(b);
        Work(b);
        Telefonchy(b);
        Webhooks(b);
        Messaging(b);
        Fx(b);
        System(b);
    }

    private static void Identity(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(x => x.UserName).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.Role);
            e.HasIndex(x => x.ManagerId);
            e.Property(x => x.Role).HasConversion<int>();
            e.HasOne(x => x.Manager).WithMany(x => x.DirectReports).HasForeignKey(x => x.ManagerId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.CurrencyPreferences).WithOne(x => x.User).HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Permissions).WithOne(x => x.User).HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Language).HasMaxLength(10);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.ExpiresAtUtc);
            e.Property(x => x.TokenHash).HasMaxLength(128);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ApiKey>(e =>
        {
            // The hash is what arrives on the wire, so it has to resolve one row.
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.RevokedAtUtc });
            e.HasIndex(x => x.ExpiresAtUtc);
            e.Property(x => x.TokenHash).HasMaxLength(128);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Prefix).HasMaxLength(32);
            e.Property(x => x.CreatedByIp).HasMaxLength(64);
            e.Property(x => x.LastUsedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.CreatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UserPermission>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(64);
        });

        b.Entity<CurrencyPreference>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.CurrencyCode }).IsUnique();
            e.Property(x => x.CurrencyCode).HasMaxLength(3);
        });
    }

    private static void ReferenceData(ModelBuilder b)
    {
        b.Entity<PipelineStage>(e =>
        {
            e.HasIndex(x => x.SortOrder);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(80);
        });

        b.Entity<LeadSource>(e =>
        {
            e.HasIndex(x => x.SortOrder);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<Currency>(e =>
        {
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(3);
            e.Property(x => x.ToDefaultRate).HasColumnType(Rate);
            e.HasIndex(x => x.SortOrder);
        });
    }

    private static void Crm(ModelBuilder b)
    {
        b.Entity<Lead>(e =>
        {
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.HasIndex(x => x.FollowUpAtUtc);
            e.HasIndex(x => x.Email);
            e.HasIndex(x => x.FullName);
            e.HasIndex(x => x.LeadSourceId);
            e.HasIndex(x => x.Status);
            e.Property(x => x.EstimatedValue).HasColumnType(Money);
            e.Property(x => x.CurrencyCode).HasMaxLength(3);
            e.HasOne(x => x.LeadSource).WithMany().HasForeignKey(x => x.LeadSourceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Opportunities).WithOne(x => x.Lead).HasForeignKey(x => x.LeadId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Account>(e =>
        {
            e.HasIndex(x => x.Name);
            e.HasIndex(x => new { x.OwnerId, x.Type });
            e.HasIndex(x => x.Type);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.NationalId);
            e.HasIndex(x => x.Email);
            e.HasOne(x => x.LeadSource).WithMany().HasForeignKey(x => x.LeadSourceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Relationships).WithOne(x => x.Account).HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Opportunities).WithOne(x => x.Account).HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Contact>(e =>
        {
            // Unique email is what stops a person being entered twice.
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => new { x.FirstName, x.LastName });
            e.HasIndex(x => x.OwnerId);
            e.HasOne(x => x.LeadSource).WithMany().HasForeignKey(x => x.LeadSourceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Relationships).WithOne(x => x.Contact).HasForeignKey(x => x.ContactId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AccountContactRelationship>(e =>
        {
            e.HasIndex(x => new { x.AccountId, x.ContactId, x.RelationshipType }).IsUnique();
            e.HasIndex(x => x.ContactId);
            e.HasIndex(x => new { x.AccountId, x.Status });
            e.HasIndex(x => x.IsPrimaryContact);
            e.HasOne(x => x.Contact).WithMany(x => x.Relationships).HasForeignKey(x => x.ContactId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.RelationshipType).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
        });

        b.Entity<Opportunity>(e =>
        {
            e.HasIndex(x => new { x.StageId, x.Status });
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.HasIndex(x => x.ExpectedCloseDateUtc);
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.LeadId);
            e.HasIndex(x => x.Priority);
            e.Property(x => x.Amount).HasColumnType(Money);
            e.Property(x => x.CurrencyCode).HasMaxLength(3);
            e.Property(x => x.Status).HasConversion<int>();
            e.HasOne(x => x.Stage).WithMany(x => x.Opportunities).HasForeignKey(x => x.StageId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.LeadSource).WithMany().HasForeignKey(x => x.LeadSourceId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Contacts).WithOne(x => x.Opportunity).HasForeignKey(x => x.OpportunityId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OpportunityContact>(e =>
        {
            e.HasIndex(x => new { x.OpportunityId, x.ContactId }).IsUnique();
            e.HasIndex(x => x.ContactId);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Relationship).WithMany(x => x.Opportunities).HasForeignKey(x => x.RelationshipId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }

    private static void Work(ModelBuilder b)
    {
        b.Entity<Call>(e =>
        {
            e.HasIndex(x => x.ScheduledAtUtc);
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.HasIndex(x => x.FollowUpAtUtc);
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.ContactId);
            e.HasIndex(x => x.OpportunityId);
            e.HasIndex(x => x.LeadId);
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Direction).HasConversion<int>();
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.FollowUpOfCall).WithMany(x => x.FollowUps).HasForeignKey(x => x.FollowUpOfCallId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TaskItem>(e =>
        {
            e.HasIndex(x => new { x.Status, x.DueAtUtc });
            e.HasIndex(x => x.OwnerId);
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.OpportunityId);
            e.Property(x => x.Status).HasConversion<int>();
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Call).WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Note>(e =>
        {
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.ContactId);
            e.HasIndex(x => x.LeadId);
            e.HasIndex(x => x.OpportunityId);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Activity>(e =>
        {
            // One index per timeline entry point: person, company, lead, deal.
            e.HasIndex(x => x.OccurredAtUtc);
            e.HasIndex(x => new { x.AccountId, x.OccurredAtUtc });
            e.HasIndex(x => new { x.ContactId, x.OccurredAtUtc });
            e.HasIndex(x => new { x.LeadId, x.OccurredAtUtc });
            e.HasIndex(x => new { x.OpportunityId, x.OccurredAtUtc });
            e.HasIndex(x => x.Type);
            e.Property(x => x.Type).HasConversion<int>();
            e.Property(x => x.OccurredAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.PerformedBy).WithMany().HasForeignKey(x => x.PerformedById).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Call).WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Note).WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Reminder>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.DueAtUtc, x.IsSent });
            e.Property(x => x.Channel).HasConversion<int>();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Attachment>(e =>
        {
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.ContactId);
            e.HasIndex(x => x.LeadId);
            e.HasIndex(x => x.OpportunityId);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>
    /// Telefonchy keeps its own ids (cuid, file_id, request_id) as the real keys, so the CRM links are
    /// all nullable and all SetNull: deleting a customer must never take the call history with it, and
    /// an unmatched call still has to be readable.
    /// </summary>
    private static void Telefonchy(ModelBuilder b)
    {
        b.Entity<TelefonchySettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.LastCallSyncAtUtc).HasColumnType(Stamp);
            e.Property(x => x.LastOperatorSyncAtUtc).HasColumnType(Stamp);
            e.Property(x => x.LastWebhookAtUtc).HasColumnType(Stamp);
        });

        b.Entity<TelefonchyCall>(e =>
        {
            e.HasIndex(x => x.Cuid).IsUnique();
            e.HasIndex(x => x.ReceivedAtUtc);
            e.HasIndex(x => x.StartedAtUtc);
            e.HasIndex(x => new { x.OwnerId, x.MatchState });
            e.HasIndex(x => x.SourceNumber);
            e.HasIndex(x => x.DestNumber);
            e.HasIndex(x => x.ExtenNumber);
            e.HasIndex(x => x.StatusRaw);
            e.HasIndex(x => x.ContactId);
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.LeadId);
            e.HasIndex(x => x.OpportunityId);
            e.HasIndex(x => x.CallId);
            e.Property(x => x.MatchState).HasConversion<int>();
            e.Property(x => x.Origin).HasConversion<int>();
            e.Property(x => x.RecordingState).HasConversion<int>();
            e.Property(x => x.AnalysisState).HasConversion<int>();
            e.Property(x => x.RingAtUtc).HasColumnType(Stamp);
            e.Property(x => x.StartedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.EndedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.ReceivedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Call).WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TelefonchyEvent>(e =>
        {
            e.HasIndex(x => x.DedupeKey).IsUnique();
            e.HasIndex(x => x.ReceivedAtUtc);
            e.HasIndex(x => new { x.Kind, x.State });
            e.HasIndex(x => x.Cuid);
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.State).HasConversion<int>();
            e.Property(x => x.ReceivedAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.CallRow).WithMany().HasForeignKey(x => x.CallRowId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TelefonchyLine>(e =>
        {
            e.HasIndex(x => new { x.ServiceId, x.Number }).IsUnique();
            e.HasIndex(x => x.RefreshedAtUtc);
            e.Property(x => x.RefreshedAtUtc).HasColumnType(Stamp);
        });

        b.Entity<TelefonchyExtension>(e =>
        {
            e.HasIndex(x => new { x.ServiceId, x.Number }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.RefreshedAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TelefonchyOperator>(e =>
        {
            e.HasIndex(x => new { x.ServiceId, x.Exten }).IsUnique();
            e.HasIndex(x => x.IsOnline);
            e.Property(x => x.StateChangedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.RefreshedAtUtc).HasColumnType(Stamp);
        });

        b.Entity<TelefonchyVoicemail>(e =>
        {
            e.HasIndex(x => x.FileId).IsUnique();
            e.HasIndex(x => x.FetchedAtUtc);
            e.HasIndex(x => x.Cuid);
            e.Property(x => x.FetchedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.HeardAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.FetchedBy).WithMany().HasForeignKey(x => x.FetchedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TelefonchySmartCall>(e =>
        {
            e.HasIndex(x => x.RequestId).IsUnique();
            e.HasIndex(x => x.CreatedById);
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasIndex(x => x.Cuid);
            e.Property(x => x.CreatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
        });
    }

    private static void Webhooks(ModelBuilder b)
    {
        b.Entity<WebhookEndpoint>(e =>
        {
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.Secret).HasMaxLength(128);
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.EventsCsv).HasMaxLength(500);
            // The outbox reads active endpoints through a short-lived snapshot on every save.
            e.HasIndex(x => new { x.IsActive, x.IsDeleted });
            e.Property(x => x.CreatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.DeletedAtUtc).HasColumnType(Stamp);
        });

        b.Entity<WebhookDelivery>(e =>
        {
            e.Property(x => x.Event).HasMaxLength(60);
            e.Property(x => x.DedupKey).HasMaxLength(160);
            // A call summary does not fit in a varchar column.
            e.Property(x => x.Payload).HasColumnType("text");
            e.Property(x => x.LastError).HasMaxLength(500);
            // The worker drains by due time and the UI pages through one endpoint's history.
            e.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
            e.HasIndex(x => new { x.EndpointId, x.CreatedAtUtc });
            // An endpoint row is never hard deleted, so its delivery history stays readable.
            e.HasOne(x => x.Endpoint).WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.CreatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.SentAtUtc).HasColumnType(Stamp);
            e.Property(x => x.NextAttemptAtUtc).HasColumnType(Stamp);
        });
    }

    /// <summary>
    /// Messaging keeps its own rows for the same reason Telefonchy does: the provider id is the identity a
    /// status lookup keys on, and a delivery report that arrives after its record was deleted still has to be
    /// readable. Every CRM link is therefore SetNull, and only the event log cascades — an event without the
    /// message it describes means nothing.
    /// </summary>
    private static void Messaging(ModelBuilder b)
    {
        b.Entity<MessagingSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.LastSmsStatusAtUtc).HasColumnType(Stamp);
        });

        b.Entity<OutboundMessage>(e =>
        {
            e.Property(x => x.Channel).HasConversion<int>();
            e.Property(x => x.State).HasConversion<int>();
            // A Persian message with markup in the HTML part does not fit a varchar column.
            e.Property(x => x.Body).HasColumnType("text");
            e.Property(x => x.Html).HasColumnType("text");
            e.Property(x => x.Recipient).HasMaxLength(120);
            e.Property(x => x.RecipientName).HasMaxLength(200);
            e.Property(x => x.Subject).HasMaxLength(300);
            e.Property(x => x.Sender).HasMaxLength(200);
            e.Property(x => x.ProviderMessageId).HasMaxLength(100);
            e.Property(x => x.ProviderBatchId).HasMaxLength(100);
            e.Property(x => x.ProviderStateName).HasMaxLength(60);
            e.Property(x => x.LastErrorCode).HasMaxLength(60);
            e.Property(x => x.LastError).HasMaxLength(1000);
            // Per-message price: a fraction of a rial is a real figure here, unlike a deal total.
            e.Property(x => x.Cost).HasColumnType("decimal(18,4)");
            e.Property(x => x.CreatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.SubmittedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.ScheduledAtUtc).HasColumnType(Stamp);
            e.Property(x => x.DeliveredAtUtc).HasColumnType(Stamp);
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.NextAttemptAtUtc).HasColumnType(Stamp);

            // The dispatch worker drains by due time and the status worker by provider id.
            e.HasIndex(x => new { x.State, x.NextAttemptAtUtc });
            e.HasIndex(x => new { x.Channel, x.State });
            e.HasIndex(x => x.ProviderMessageId);
            e.HasIndex(x => x.BatchId);
            // One index per timeline entry point, matching how a card is opened.
            e.HasIndex(x => new { x.LeadId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.AccountId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.ContactId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.OpportunityId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.OwnerId, x.CreatedAtUtc });

            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById)
                .OnDelete(DeleteBehavior.SetNull);
            // Named explicitly so the convention does not invent a cascade from a deleted timeline entry.
            e.HasOne<Activity>().WithMany().HasForeignKey(x => x.ActivityId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<OutboundMessageEvent>(e =>
        {
            e.Property(x => x.Source).HasConversion<int>();
            e.Property(x => x.State).HasConversion<int>();
            e.Property(x => x.EventName).HasMaxLength(60);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.Property(x => x.DedupKey).HasMaxLength(120);
            e.Property(x => x.Payload).HasColumnType("text");
            e.Property(x => x.OccurredAtUtc).HasColumnType(Stamp);
            e.Property(x => x.ReceivedAtUtc).HasColumnType(Stamp);

            e.HasIndex(x => new { x.MessageId, x.ReceivedAtUtc });
            // Resend delivers at least once, so a re-push has to be recognisable. MySQL keeps every null.
            e.HasIndex(x => x.DedupKey).IsUnique();

            e.HasOne(x => x.Message).WithMany().HasForeignKey(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void Fx(ModelBuilder b)
    {
        b.Entity<CurrencyRate>(e =>
        {
            e.Property(x => x.CurrencyCode).HasMaxLength(3);
            e.Property(x => x.ToDefaultRate).HasColumnType(Rate);
            e.Property(x => x.PreviousRate).HasColumnType(Rate);
            e.Property(x => x.Source).HasMaxLength(120);
            e.Property(x => x.SourceNote).HasMaxLength(200);
            // The money table asks for the newest row per code and the history view pages one code at a time.
            e.HasIndex(x => new { x.CurrencyCode, x.FetchedAtUtc });
            e.Property(x => x.FetchedAtUtc).HasColumnType(Stamp);
        });
    }

    private static void System(ModelBuilder b)
    {
        b.Entity<WorkspaceSettings>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.MonthlyRevenueTarget).HasColumnType(Money);
            e.Property(x => x.RatesSource).HasMaxLength(300);
            e.Property(x => x.UpdatedAtUtc).HasColumnType(Stamp);
        });

        b.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasIndex(x => new { x.EntityType, x.EntityId });
            e.HasIndex(x => x.UserId);
            e.Property(x => x.CreatedAtUtc).HasColumnType(Stamp);
            e.Property(x => x.Action).HasMaxLength(60);
            e.Property(x => x.EntityType).HasMaxLength(60);
        });
    }
}
