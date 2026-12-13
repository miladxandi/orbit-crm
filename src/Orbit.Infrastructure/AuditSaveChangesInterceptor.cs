using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Orbit.Application.Common;
using Microsoft.Extensions.Logging;
using Orbit.Domain.Crm;
using Microsoft.EntityFrameworkCore;
using Orbit.Domain.Common;
using Orbit.Infrastructure.Webhooks;

namespace Orbit.Infrastructure;

/// <summary>
/// Writes one <see cref="AuditLog"/> row per changed entity, recording only the properties that actually
/// differ, and queues the outbound webhook events the same changes produced. Runs inside the same transaction
/// as the save, so neither the trail nor the events can describe a write that did not happen.
/// <para>
/// The operating-system event record is the third copy, and it is written after the save returns: a rolled back
/// transaction must not leave an event in the Windows Event Log or the journal either, and a synchroniser needs
/// to be sure that whatever it reads really landed.
/// </para>
/// </summary>
public class AuditSaveChangesInterceptor(ICurrentUser currentUser, WebhookEndpointDirectory endpoints,
    ILogger<AuditSaveChangesInterceptor> logger, ISystemEventLog? systemLog = null, IDemoMode? demo = null) : SaveChangesInterceptor
{
    private static readonly string[] Ignored =
    [
        nameof(EntityBase.Id), nameof(EntityBase.CreatedAtUtc), nameof(EntityBase.CreatedById),
        nameof(EntityBase.UpdatedAtUtc), nameof(EntityBase.UpdatedById), nameof(EntityBase.IsDeleted),
        nameof(EntityBase.DeletedAtUtc), nameof(EntityBase.DeletedById), "PasswordHash", "TokenHash", "Secret"
    ];

    /// <summary>One save at a time per context, so a list on the instance is the right home for the batch.</summary>
    private readonly List<SystemEventEntry> pending = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Collect(eventData.Context, endpoints.Active());
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken ct = default)
    {
        Collect(eventData.Context, await endpoints.ActiveAsync(ct));
        return await base.SavingChangesAsync(eventData, result, ct);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Flush();
        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken ct = default)
    {
        Flush();
        return await base.SavedChangesAsync(eventData, result, ct);
    }

    /// <summary>
    /// Hands the batch to the OS log. Only reached when the save came back, and never allowed to speak: a log
    /// that cannot be written is an operator problem, not a reason to lose the user's save.
    /// </summary>
    private void Flush()
    {
        if (pending.Count == 0 || systemLog is not { Enabled: true })
        {
            pending.Clear();
            return;
        }

        foreach (var entry in pending) systemLog.Write(entry);
        pending.Clear();
    }

    private void Collect(DbContext? context, IReadOnlyList<WebhookEndpoint> endpoints)
    {
        if (context is not OrbitDbContext db) return;

        // A save that threw never reaches SavedChanges, so its half-built batch is dropped here rather than
        // flushed by whatever succeeds next.
        pending.Clear();

        // A demo has no trail of its own making. The one write a visitor can trigger is a sign-in, and a row
        // for that would be the only thing the audit log ever contained here; the same holds for the system
        // scope the first boot seeds the fictional dataset inside, whose few hundred rows would otherwise
        // bury the history that dataset deliberately carries.
        if (demo is { Enabled: true }) return;

        var now = DateTime.UtcNow;
        var entries = db.ChangeTracker.Entries<EntityBase>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        foreach (var entry in entries)
        {
            var changes = Diff(entry);
            if (changes.Count == 0 && entry.State == EntityState.Modified) continue;

            db.AuditLogs.Add(new AuditLog
            {
                UserId = currentUser.UserId,
                UserName = currentUser.UserName,
                Action = entry.State switch
                {
                    EntityState.Added => "create",
                    EntityState.Deleted => "soft_delete",
                    _ => "update"
                },
                EntityType = entry.Entity.GetType().Name,
                EntityId = entry.Entity.Id,
                ChangesJson = changes.Count == 0 ? null : JsonSerializer.Serialize(changes),
                CreatedAtUtc = now
            });
        }

        // Same change set, same transaction. Queued after the audit rows so a webhook failure can never be
        // mistaken for a lost trail entry, and never for a failed write either.
        pending.AddRange(WebhookOutbox.Collect(db, endpoints, currentUser, logger, systemLog));
    }

    private static Dictionary<string, object?> Diff(EntityEntry entry)
    {
        var changes = new Dictionary<string, object?>();

        foreach (var property in entry.Properties)
        {
            if (Array.IndexOf(Ignored, property.Metadata.Name) >= 0) continue;
            if (property.Metadata.IsForeignKey()) continue;
            if (property.Metadata.IsPrimaryKey()) continue;

            switch (entry.State)
            {
                case EntityState.Added:
                    if (property.CurrentValue is not null) changes[property.Metadata.Name] = property.CurrentValue;
                    break;
                case EntityState.Modified when property.IsModified:
                    changes[property.Metadata.Name] = new { from = property.OriginalValue, to = property.CurrentValue };
                    break;
                case EntityState.Deleted:
                    changes[property.Metadata.Name] = property.OriginalValue;
                    break;
            }
        }

        return changes;
    }
}
