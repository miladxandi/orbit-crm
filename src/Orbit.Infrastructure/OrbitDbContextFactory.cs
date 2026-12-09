using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Migrations;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Data;

namespace Orbit.Infrastructure;

/// <summary>
/// Lets <c>dotnet ef</c> build the model without starting the API host, so migrations can be generated
/// while the dev API is running. <c>migrations add</c> never opens the connection; only
/// <c>database update</c> needs a real one, given through ORBIT_CONNECTION.
/// </summary>
public sealed class OrbitDbContextFactory : IDesignTimeDbContextFactory<OrbitDbContext>
{
    public OrbitDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<OrbitDbContext>()
            .UseMySQL(ConnectionString())
            .ReplaceService<IHistoryRepository, MariaDbMySqlHistoryRepository>()
            .Options;

        return new OrbitDbContext(options, new SystemCurrentUser());
    }

    private static string ConnectionString()
    {
        var fromEnv = Environment.GetEnvironmentVariable("ORBIT_CONNECTION");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        foreach (var dir in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            foreach (var file in new[]
                     {
                         Path.Combine(dir, "appsettings.json"),
                         Path.Combine(dir, "..", "Orbit.Api", "appsettings.json"),
                         Path.Combine(dir, "..", "..", "..", "Orbit.Api", "appsettings.json")
                     })
            {
                if (!File.Exists(file)) continue;

                var line = File.ReadLines(file)
                    .FirstOrDefault(l => l.Contains("\"Orbit\"", StringComparison.Ordinal) &&
                                         l.Contains("server=", StringComparison.OrdinalIgnoreCase));

                var value = line?.Split(':', 2) is { Length: 2 } pair
                    ? pair[1].Trim().TrimEnd(',').Trim('"')
                    : null;

                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
        }

        return "server=127.0.0.1;port=3306;database=orbit_crm;uid=root;pwd=;charset=utf8mb4;";
    }
}
