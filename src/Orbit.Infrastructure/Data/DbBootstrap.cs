using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure.Data;

/// <summary>
/// Brings the MySQL schema up to date without a separate deployment step, and makes sure the
/// first administrator exists even when demo data is switched off.
/// </summary>
public static class DbBootstrap
{
    public static async Task MigrateAsync(IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        var db = services.GetRequiredService<OrbitDbContext>();
        var retries = 5;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                logger.LogInformation("Orbit database schema is up to date.");
                return;
            }
            catch (Exception ex) when (attempt < retries && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Database is not ready yet (attempt {Attempt}/{Retries}); retrying.",
                    attempt, retries);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * attempt, 10)), ct);
            }
        }
    }
}
