using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Orbit.Application.Common;
using Orbit.Infrastructure;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Data;

namespace Orbit.Tests;

/// <summary>
/// MySql.EntityFrameworkCore locks the migration run with <c>GET_LOCK('__EFMigrationsLock',-1)</c> and casts the
/// answer to long. MariaDB answers NULL for a negative timeout, which surfaces as
/// "Unable to cast object of type 'System.DBNull' to type 'System.Int64'" before any migration is applied, so the
/// API crash-loops on startup. The app has to migrate through a repository that asks for a finite timeout.
/// </summary>
public sealed class MigrationLockTests
{
    [Fact]
    public async Task OrbitData_UsesTheHistoryRepository_WithAMariaDbSafeLock()
    {
        var connection = Environment.GetEnvironmentVariable("ORBIT_TEST_CONNECTION")
                         ?? "server=127.0.0.1;port=3306;uid=root;pwd=;charset=utf8mb4;database=orbit_crm;";

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Orbit"] = connection })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<ICurrentUser, SystemCurrentUser>();
        services.AddOrbitData(config);

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();
        var history = ((IInfrastructure<IServiceProvider>)db).GetService<IHistoryRepository>();

        Assert.IsType<MariaDbMySqlHistoryRepository>(history);

        await using var migrationLock = await history.AcquireDatabaseLockAsync();
        Assert.NotNull(migrationLock);
    }
}
