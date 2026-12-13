using Microsoft.JSInterop;
using Orbit.ApiClient;
using Orbit.ApiClient.Auth;
using Orbit.Ui;
using Orbit.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Every Orbit.Application contract is served over HTTP by the Open API.
builder.Services.AddOrbitApiClient(builder.Configuration);

// The browser keeps the session in localStorage, so a refresh does not sign the user out. The store is
// scoped to the circuit and the JSRuntime is the circuit's own, so two users never share tokens.
builder.Services.AddScoped<ITokenStore>(sp => new DelegatingTokenStore(
    async ct =>
    {
        var js = sp.GetRequiredService<IJSRuntime>();
        var pair = await js.InvokeAsync<TokenPair?>("orbitUi.tokens.read", ct);

        return pair is null ? (null, null) : (pair.Access, pair.Refresh);
    },
    async (access, refresh) =>
    {
        var js = sp.GetRequiredService<IJSRuntime>();
        await js.InvokeVoidAsync("orbitUi.tokens.write", access, refresh);
    },
    async () =>
    {
        var js = sp.GetRequiredService<IJSRuntime>();
        await js.InvokeVoidAsync("orbitUi.tokens.clear");
    }));

builder.Services.AddOrbitUi();

// The error tracker, in step with the block in src/Orbit.Api/Program.cs — change both. Glitchtip speaks the
// Sentry wire protocol, so the stock SDK is the client; an empty DSN leaves it disabled.
builder.UseSentry(sentry =>
{
    sentry.Dsn = builder.Configuration["Orbit:Sentry:Dsn"] ?? string.Empty;
    sentry.DefaultTags["component"] = "web";
    sentry.TracesSampleRate = null;
    sentry.AutoSessionTracking = false;
    sentry.MinimumEventLevel = LogLevel.None;
    sentry.MinimumBreadcrumbLevel = LogLevel.Information;
    sentry.MaxBreadcrumbs = 40;
    sentry.SendDefaultPii = false;
});

// What a circuit does with an exception no page caught lives in Components/Root.razor: the boundary there is
// the one that reports it, because it is also the component that has to render something in its place.

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Orbit.Ui.Components.Btn).Assembly);

app.Run();

/// <summary>The localStorage shape written by <c>orbitUi.tokens</c>.</summary>
internal sealed record TokenPair(string? Access, string? Refresh);
