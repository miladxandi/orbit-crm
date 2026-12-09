using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Domain.Identity;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Data;
using Orbit.Infrastructure.Fx;
using Orbit.Infrastructure.Services;
using Orbit.Infrastructure.Webhooks;

namespace Orbit.Infrastructure;

/// <summary>Turns the layers into a runnable set of services. Both hosts call the same two methods.</summary>
public static class OrbitServices
{
    public static IServiceCollection AddOrbitData(this IServiceCollection services, IConfiguration config)
    {
        var connection = config.GetConnectionString("Orbit")
            ?? throw new InvalidOperationException("ConnectionStrings:Orbit تنظیم نشده است.");

        services.AddMemoryCache();

        // The audit interceptor queues webhook rows on every save, so the endpoint snapshot belongs to the data
        // layer: a host that registers only AddOrbitData still has a constructible interceptor. One snapshot for
        // the whole process, because an endpoint list is workspace configuration, not per-user data.
        services.AddSingleton(sp => new WebhookEndpointDirectory(sp.GetRequiredService<IMemoryCache>(),
            async ct =>
            {
                await using var scope = sp.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<OrbitDbContext>();
                return await db.WebhookEndpoints.AsNoTracking().Where(x => x.IsActive).ToListAsync(ct);
            }));

        // Every changed record, mirrored into the operating system's own event log (Windows Event Log, the
        // systemd journal, and always a JSONL file). Process-wide: one event log handle, one journal socket, one
        // retention policy, whatever the host.
        services.AddSingleton<ISystemEventLog>(sp => SystemEventLog.Create(config,
            sp.GetRequiredService<ILogger<SystemEventLog>>()));

        services.AddScoped<AuditSaveChangesInterceptor>();
        services.AddDbContext<OrbitDbContext>((provider, options) =>
        {
            options.UseMySQL(connection, mysql => mysql.EnableRetryOnFailure(3));
            options.ReplaceService<IHistoryRepository, MariaDbMySqlHistoryRepository>();
            options.AddInterceptors(provider.GetRequiredService<AuditSaveChangesInterceptor>());
        });

        return services;
    }

    public static IServiceCollection AddOrbit(this IServiceCollection services, IConfiguration config)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.Configure<AuthOptions>(config.GetSection(AuthOptions.SectionName));

        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddSingleton<TokenService>();
        services.AddScoped<ApiKeyAuthenticator>();
        services.AddScoped<IMoneyConverter, MoneyConverter>();
        services.AddScoped<DbSeeder>();
        services.AddTransient<IPasswordHasher<User>, PasswordHasher<User>>();

        services.AddScoped<ILeadService, LeadService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IContactService, ContactService>();
        services.AddScoped<IRelationshipService, RelationshipService>();
        services.AddScoped<IOpportunityService, OpportunityService>();
        services.AddScoped<ICallService, CallService>();
        services.AddScoped<ITaskService, TaskService>();
        services.AddScoped<INoteService, NoteService>();
        services.AddScoped<IActivityService, ActivityService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<ITeamService, TeamService>();
        services.AddScoped<IAttachmentService, AttachmentService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IApiKeyService, ApiKeyService>();
        services.AddScoped<IGlobalSearchService, GlobalSearchService>();

        services.AddHttpClient(TelefonchyGateway.HttpClientName)
            .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        services.AddHttpClient(HttpWebhookSender.HttpClientName)
            .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        // A rate feed is a public internet call on a timer: a short timeout, because the workspace keeps working
        // with its stored rates while an unreachable aggregator hangs.
        services.AddHttpClient(ErApiFxRateProvider.HttpClientName)
            .SetHandlerLifetime(TimeSpan.FromMinutes(5))
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddScoped<FxRateSync>();

        // The endpoint snapshot itself is registered by AddOrbitData, where the audit interceptor needs it.
        services.AddScoped<IWebhookSender, HttpWebhookSender>();
        services.AddScoped<WebhookDispatch>();
        services.AddScoped<IWebhookService, WebhookService>();

        services.AddScoped<TelefonchyMatcher>();
        services.AddScoped<TelefonchyWriter>();
        services.AddScoped<TelefonchySync>();
        services.AddScoped<ITelefonchyGateway, TelefonchyGateway>();
        services.AddScoped<ITelefonchyService, TelefonchyService>();
        services.AddScoped<ITelefonchyIngestor, TelefonchyIngestor>();

        return services;
    }
}
