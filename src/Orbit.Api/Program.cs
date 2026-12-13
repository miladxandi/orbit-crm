using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using Orbit.Api.Auth;
using Orbit.Api.Filters;
using Orbit.Api.Mcp;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Infrastructure;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Data;
using Orbit.Infrastructure.Services;
using Orbit.Infrastructure.Fx;
using Orbit.Infrastructure.Webhooks;

var builder = WebApplication.CreateBuilder(args);

// The demo switch is read before anything else, because it also decides whether this process is allowed to
// talk to the outside world at all: a deployment that is only being shown to people must not spend credit on
// an SMS provider or push events to somebody's webhook.
var demo = new DemoMode(builder.Configuration);
builder.Services.AddSingleton<IDemoMode>(demo);

builder.Services.AddOrbitData(builder.Configuration);
builder.Services.AddOrbit(builder.Configuration);

// The error tracker. Glitchtip speaks the Sentry wire protocol, so the stock SDK is the client and the DSN is
// the whole configuration; an empty DSN leaves the SDK disabled, and a capture is then a no-op rather than a
// call out to the network. The same block lives in src/Orbit.Web/Program.cs — change both.
builder.UseSentry(sentry =>
{
    sentry.Dsn = builder.Configuration["Orbit:Sentry:Dsn"] ?? string.Empty;
    sentry.DefaultTags["component"] = "api";
    // Errors only. Glitchtip stores events, not performance data, so no spans and no release-health sessions.
    sentry.TracesSampleRate = null;
    sentry.AutoSessionTracking = false;
    // One event per failure, raised deliberately where the failure is decided (ApiErrorFilter). A log line is
    // a breadcrumb: several loggers seeing one exception must not post several copies of it.
    sentry.MinimumEventLevel = LogLevel.None;
    sentry.MinimumBreadcrumbLevel = LogLevel.Information;
    sentry.MaxBreadcrumbs = 40;
    // An error report is not the place for an identity — no IP address, no cookies, no user name.
    sentry.SendDefaultPii = false;
});

// Pulls call detail records, operator state, pending audio and finished analyses on the stored schedule.
// Outbound traffic is off in a demo, so the worker that would produce it is not even registered.
if (!demo.Enabled)
{
    builder.Services.AddHostedService<TelefonchySyncWorker>();

    // Drains the outbound webhook queue; idle without an endpoint, gated by Orbit:Integrations:Webhooks:Enabled.
    builder.Services.AddHostedService<WebhookDispatchWorker>();

    // Refreshes the currency rate table for workspaces that switched RatesAutoRefresh on. Nothing happens while
    // that setting is off, so enabling the feature never rewrites money numbers by itself.
    builder.Services.AddHostedService<FxRateWorker>();

    // Hands queued SMS and email to their providers, and (because sms.ir has no status webhook) goes back for the
    // delivery report afterwards. Both are idle until the credentials exist in Settings.
    builder.Services.AddHostedService<MessageDispatchWorker>();
    builder.Services.AddHostedService<SmsStatusWorker>();
}

builder.Services.AddControllers(options =>
{
    options.Filters.Add<ApiErrorFilter>();
    options.Filters.Add<DemoReadOnlyFilter>();
})
    .AddJsonOptions(json => json.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer()
    .AddScheme<ApiKeyOptions, ApiKeyHandler>(ApiKeyAuthenticator.Scheme, "Orbit API key", null);
builder.Services.ConfigureOptions<JwtBearerSetup>();

// A policy answers to either credential, so none of the [Authorize] sites had to learn about API keys.
static Action<AuthorizationPolicyBuilder> Grant(Action<AuthorizationPolicyBuilder> configure) => policy =>
{
    policy.AuthenticationSchemes.Add(JwtBearerDefaults.AuthenticationScheme);
    policy.AuthenticationSchemes.Add(ApiKeyAuthenticator.Scheme);
    configure(policy);
};

var authorization = builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.SignIn, Grant(p => p.RequireAuthenticatedUser()))
    .AddPolicy(Policies.Administrator, Grant(p => p.RequireRole(nameof(UserRole.Administrator))))
    .AddPolicy(Policies.ManagerOrAdministrator, Grant(p =>
        p.RequireRole(nameof(UserRole.SalesManager), nameof(UserRole.Administrator))));

// One policy per permission code, answered from the token claims: no database round trip per request.
foreach (var code in Permissions.All)
{
    authorization.AddPolicy(Policies.For(code), Grant(p => p.RequireAuthenticatedUser()
        .RequireAssertion(context => context.User.FindAll(TokenService.PermissionClaim)
            .Any(claim => claim.Value == code))));
}

builder.Services.AddOrbitRateLimiting(builder.Configuration);

const string OrbitCors = "orbit-clients";
builder.Services.AddCors(options => options.AddPolicy(OrbitCors, policy => policy
    .WithOrigins(builder.Configuration.GetSection("Orbit:Cors:Origins").Get<string[]>() ?? ["http://localhost:5100"])
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

// Model-facing tools over the same services the controllers use, mounted at /api/mcp.
builder.Services.AddOrbitMcp(builder.Configuration);

builder.Services.AddEndpointsApiExplorer();

// Swashbuckle's default schemaId is the bare type name, and this API reuses names two ways: PagedResult<T>
// closes over several item types, and AccountsController and LeadsController each nest an AssignRequest.
// Both collide, SchemaRepository.RegisterType throws, and /swagger/v1/swagger.json answers 500.
static string SchemaId(Type type)
{
    if (type.IsGenericType)
    {
        var backtick = type.Name.IndexOf('`');
        var bare = backtick < 0 ? type.Name : type.Name[..backtick];
        return bare + "Of" + string.Concat(type.GetGenericArguments().Select(SchemaId));
    }

    return type.DeclaringType is { } outer ? SchemaId(outer) + "." + type.Name : type.Name;
}

builder.Services.AddSwaggerGen(gen =>
{
    gen.CustomSchemaIds(SchemaId);

    gen.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Orbit CRM — Open API",
        Version = "v1",
        Description = "API for the Orbit sales CRM. Every write is validated server side and scoped to " +
                      "the caller's permissions and team."
    });

    var scheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
    };
    gen.AddSecurityDefinition("Bearer", scheme);
    gen.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = [] });

    // Offered as an alternative credential, not required: the requirement above stays the documented default.
    gen.AddSecurityDefinition("OrbitApiKey", new OpenApiSecurityScheme
    {
        Name = ApiKeyAuthenticator.HeaderName,
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "کلید API ساخته‌شده در تنظیمات («کلیدهای API»). جایگزین توکن JWT است.",
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "OrbitApiKey" }
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(ui =>
{
    ui.SwaggerEndpoint("/swagger/v1/swagger.json", "Orbit CRM v1");
    ui.DocumentTitle = "Orbit CRM API";
    ui.RoutePrefix = "api-docs";
});

app.UseCors(OrbitCors);
app.UseAuthentication();
app.UseAuthorization();

// After authorization: a JWT sets the user during authentication, but a key only appears in HttpContext.User
// once the multi-scheme policy has run. Before that both would share one ip partition.
app.UseRateLimiter();
app.MapControllers();
app.MapOrbitMcp();
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

var database = app.Configuration.GetSection("Orbit:Database");
if (demo.Enabled)
{
    app.Logger.LogWarning(
        "نسخه نمایشی فعال است: هیچ تغییری در پایگاه داده ثبت نمی‌شود و هیچ تماسی با سرویس‌های بیرونی گرفته نمی‌شود.");
}

if (database.GetValue("MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    await DbBootstrap.MigrateAsync(scope.ServiceProvider, app.Logger, CancellationToken.None);

    if (database.GetValue("SeedOnStartup", false))
    {
        // A demo without data only shows empty screens, so the switch seeds the fictional dataset by itself: an
        // operator sets one variable, not two. The seeder is also the one writer a demo deployment performs
        // itself, so it opens the exception rather than asking the guards to look the other way for the process.
        using (demo.AllowSystemWrites())
        {
            await scope.ServiceProvider.GetRequiredService<DbSeeder>().RunAsync(
                database.GetValue("SeedDemoData", true) || demo.Enabled, app.Logger, CancellationToken.None);
        }
    }
}

app.Run();

/// <summary>Publishes the entry point for the integration tests.</summary>
public partial class Program;
