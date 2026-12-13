using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Orbit.Application.Common;
using Orbit.Domain.Crm;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure;

public class OrbitDbContext(DbContextOptions<OrbitDbContext> options, ICurrentUser currentUser)
    : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<UserPermission> UserPermissions => Set<UserPermission>();
    public DbSet<CurrencyPreference> CurrencyPreferences => Set<CurrencyPreference>();

    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<AccountContactRelationship> Relationships => Set<AccountContactRelationship>();
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<OpportunityContact> OpportunityContacts => Set<OpportunityContact>();
    public DbSet<PipelineStage> PipelineStages => Set<PipelineStage>();
    public DbSet<LeadSource> LeadSources => Set<LeadSource>();
    public DbSet<Currency> Currencies => Set<Currency>();

    public DbSet<Call> Calls => Set<Call>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<Reminder> Reminders => Set<Reminder>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<WorkspaceSettings> WorkspaceSettings => Set<WorkspaceSettings>();

    public DbSet<TelefonchySettings> TelefonchySettings => Set<TelefonchySettings>();
    public DbSet<TelefonchyCall> TelefonchyCalls => Set<TelefonchyCall>();
    public DbSet<TelefonchyEvent> TelefonchyEvents => Set<TelefonchyEvent>();
    public DbSet<TelefonchyLine> TelefonchyLines => Set<TelefonchyLine>();
    public DbSet<TelefonchyExtension> TelefonchyExtensions => Set<TelefonchyExtension>();
    public DbSet<TelefonchyOperator> TelefonchyOperators => Set<TelefonchyOperator>();
    public DbSet<TelefonchyVoicemail> TelefonchyVoicemails => Set<TelefonchyVoicemail>();
    public DbSet<TelefonchySmartCall> TelefonchySmartCalls => Set<TelefonchySmartCall>();

    public DbSet<WebhookEndpoint> WebhookEndpoints => Set<WebhookEndpoint>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public DbSet<MessagingSettings> MessagingSettings => Set<MessagingSettings>();
    public DbSet<OutboundMessage> OutboundMessages => Set<OutboundMessage>();
    public DbSet<OutboundMessageEvent> OutboundMessageEvents => Set<OutboundMessageEvent>();

    public DbSet<CurrencyRate> CurrencyRates => Set<CurrencyRate>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurations();
        ApplySoftDeleteFilters(modelBuilder);
    }

    /// <summary>
    /// Adds "AND NOT IsDeleted" to every query of a soft-deletable entity, so a
    /// deleted record disappears from the product but stays in the database.
    /// </summary>
    private static void ApplySoftDeleteFilters(ModelBuilder modelBuilder)
    {
        var apply = typeof(OrbitDbContext)
            .GetMethod(nameof(ApplySoftDeleteFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(EntityBase).IsAssignableFrom(entityType.ClrType)) continue;
            apply.MakeGenericMethod(entityType.ClrType).Invoke(null, [modelBuilder]);
        }
    }

    private static void ApplySoftDeleteFilter<TEntity>(ModelBuilder modelBuilder) where TEntity : EntityBase
    {
        modelBuilder.Entity<TEntity>().HasQueryFilter(e => !e.IsDeleted);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAudit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        StampAudit();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    /// <summary>
    /// Fills audit columns and turns deletes into soft deletes. Change auditing
    /// rows are produced by <see cref="AuditSaveChangesInterceptor"/>.
    /// </summary>
    private void StampAudit()
    {
        var now = DateTime.UtcNow;
        var actingUserId = currentUser.UserId;

        foreach (var entry in ChangeTracker.Entries<EntityBase>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    if (entry.Entity.CreatedAtUtc == default) entry.Entity.CreatedAtUtc = now;
                    entry.Entity.CreatedById ??= actingUserId;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAtUtc = now;
                    entry.Entity.UpdatedById = actingUserId ?? entry.Entity.UpdatedById;
                    break;
                case EntityState.Deleted:
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.DeletedAtUtc = now;
                    entry.Entity.DeletedById = actingUserId;
                    entry.Entity.UpdatedAtUtc = now;
                    break;
            }
        }
    }
}
