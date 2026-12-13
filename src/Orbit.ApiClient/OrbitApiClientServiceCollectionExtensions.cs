using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Orbit.ApiClient.Auth;
using Orbit.ApiClient.Http;
using Orbit.ApiClient.Money;
using Orbit.ApiClient.Modules;
using Orbit.Application;
using Orbit.Application.Common;

namespace Orbit.ApiClient;

/// <summary>One call wires the whole HTTP layer.</summary>
public static class OrbitApiClientServiceCollectionExtensions
{
    /// <summary>Shorthand for the only option a host usually sets: where the API lives.</summary>
    public static IServiceCollection AddOrbitApiClient(this IServiceCollection services, string baseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        return services.AddOrbitApiClient(options => options.BaseAddress = new Uri(baseUrl));
    }

    /// <summary>
    /// Registers every <see cref="Orbit.Application"/> service interface over HTTP, so a Razor page that
    /// injects <see cref="ILeadService"/> compiles unchanged for the web host, the MAUI host and the server
    /// (which uses Orbit.Infrastructure instead). Nothing here caches, authorises or applies business rules:
    /// the API owns those and this client mirrors its contract.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configure">Points the client at the API and names the host ("web" or "maui").</param>
    /// <remarks>
    /// Lifetimes: everything that belongs to a session — the token store, the events, the module clients
    /// and the money table — is scoped or transient, so a Blazor Server circuit can never read another
    /// user's token. A host that keeps its tokens elsewhere (localStorage on WebAssembly, SecureStorage on
    /// MAUI) registers its own <see cref="ITokenStore"/> <em>before</em> calling this method;
    /// <c>TryAdd</c> leaves it alone. The store also travels on every request, because the handler chain
    /// itself is pooled by <c>IHttpClientFactory</c>.
    /// </remarks>
    public static IServiceCollection AddOrbitApiClient(this IServiceCollection services,
        Action<OrbitClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(services);

        var options = new OrbitClientOptions();
        configure(options);

        if (options.BaseAddress is null)
            throw new InvalidOperationException("OrbitClientOptions.BaseAddress is required.");

        // Without the trailing slash a relative request URL drops the last segment of the root.
        if (!options.BaseAddress.AbsolutePath.EndsWith('/'))
            options.BaseAddress = new Uri(options.BaseAddress.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);

        var json = OrbitJson.Create();

        services.TryAddSingleton(options);
        services.TryAddSingleton(json);
        services.TryAddScoped<ITokenStore, MemoryTokenStore>();
        services.TryAddScoped<AuthEvents>();

        // The sign-out button in the UI asks for the refresh token through this seam.
        services.TryAddScoped<ISignedInSession, SessionTokens>();

        // The refresh call must not pass through AuthHandler again, hence its own plain client.
        services.AddHttpClient(AuthHandler.RefreshClientName, client =>
        {
            client.BaseAddress = options.BaseAddress;
            client.Timeout = options.AuthTimeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"orbit-{options.ClientName}/1.0");
        });

        services.AddHttpClient(OrbitHttpClient.ClientName, client =>
        {
            client.BaseAddress = options.BaseAddress;
            client.Timeout = options.Timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"orbit-{options.ClientName}/1.0");
        }).AddHttpMessageHandler<AuthHandler>();

        services.AddTransient<AuthHandler>();
        services.AddTransient<OrbitHttpClient>(CreateHttpClient);

        // The rate table belongs to the signed-in session, so it is scoped like the token store behind it.
        services.TryAddScoped<ClientMoneyConverter>();
        services.TryAddScoped<IMoneyConverter>(sp => sp.GetRequiredService<ClientMoneyConverter>());

        Register<ILeadService, LeadApiClient>(services);
        Register<IAccountService, AccountApiClient>(services);
        Register<IContactService, ContactApiClient>(services);
        Register<IRelationshipService, RelationshipApiClient>(services);
        Register<IOpportunityService, OpportunityApiClient>(services);
        Register<ICallService, CallApiClient>(services);
        Register<ITaskService, TaskApiClient>(services);
        Register<INoteService, NoteApiClient>(services);
        Register<IActivityService, ActivityApiClient>(services);
        Register<IDashboardService, DashboardApiClient>(services);
        Register<IReportService, ReportApiClient>(services);
        Register<ISettingsService, SettingsApiClient>(services);
        Register<IApiKeyService, ApiKeyApiClient>(services);
        Register<IWebhookService, WebhookApiClient>(services);
        Register<ITeamService, TeamApiClient>(services);
        Register<IAttachmentService, AttachmentApiClient>(services);
        Register<IAuthService, AuthApiClient>(services);
        Register<IGlobalSearchService, GlobalSearchApiClient>(services);
        Register<ITelefonchyService, TelefonchyApiClient>(services);
        Register<IMessagingService, MessagingApiClient>(services);

        // Identity comes from the stored access token, so the UI can ask about permissions while rendering.
        services.TryAddScoped<ICurrentUser>(sp => new ClientCurrentUser(
            sp.GetRequiredService<ITokenStore>(),
            sp.GetRequiredService<AuthEvents>(),
            sp.GetRequiredService<ITeamService>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<ClientCurrentUser>>()));

        return services;
    }

    /// <summary>
    /// Builds the shared plumbing from the caller's scope: the pooled, authenticated <see cref="HttpClient"/>
    /// from the factory, but the scope's own token store and events.
    /// </summary>
    private static OrbitHttpClient CreateHttpClient(IServiceProvider sp)
    {
        var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient(OrbitHttpClient.ClientName);

        return new OrbitHttpClient(http, sp.GetRequiredService<ITokenStore>(), sp.GetRequiredService<AuthEvents>(),
            sp.GetRequiredService<OrbitClientOptions>(),
            // The container copy is for the host's convenience; the wire format is always ours.
            OrbitJson.Default,
            sp.GetService<Microsoft.Extensions.Logging.ILogger<OrbitHttpClient>>());
    }

    private static void Register<TInterface, TImplementation>(IServiceCollection services)
        where TImplementation : class, TInterface
        where TInterface : class
        => services.TryAddTransient<TInterface, TImplementation>();
}
