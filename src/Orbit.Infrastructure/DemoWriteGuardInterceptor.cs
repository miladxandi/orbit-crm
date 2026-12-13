using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Orbit.Application.Common;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure;

/// <summary>
/// The last line of the demo switch: while <see cref="IDemoMode.Enabled"/> is on, no save that would
/// change a record goes through.
/// <para>
/// The HTTP layer already refuses a write before it reaches a service, so this guard exists for the paths
/// that do not arrive as an HTTP verb — an MCP tool call, or a service called in process. Those go straight
/// to the application services, and the services have no idea which deployment they are running in.
/// </para>
/// <para>
/// Registered ahead of <see cref="AuditSaveChangesInterceptor"/> on purpose: throwing here means the audit
/// rows and the webhook events of a refused change are never built, so the trail cannot describe a write
/// that did not happen.
/// </para>
/// </summary>
public sealed class DemoWriteGuardInterceptor(IDemoMode demo) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Refuse(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken ct = default)
    {
        Refuse(eventData.Context);
        return base.SavingChangesAsync(eventData, result, ct);
    }

    private void Refuse(DbContext? context)
    {
        if (context is not OrbitDbContext db) return;
        if (demo.AllowsWrites) return;

        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (IsSession(entry.Entity)) continue;

            throw new DomainRuleException(demo.Notice, DemoMode.RefusalCode);
        }
    }

    /// <summary>
    /// Signing in writes a refresh token, and a demo that cannot sign anybody in is not a demo. Nothing
    /// else is exempt: the seeder runs inside <see cref="IDemoMode.AllowSystemWrites"/> instead, so an
    /// entity added by a request is refused whatever its type.
    /// </summary>
    private static bool IsSession(object entity) => entity is RefreshToken;
}
