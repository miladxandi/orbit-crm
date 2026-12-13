using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Orbit.Api.Filters;
using Orbit.Application.Common;
using Orbit.Infrastructure;

namespace Orbit.Api.Mcp;

/// <summary>
/// Mounts an MCP server inside the API process, on the same JWT bearer scheme as the REST endpoints.
///
/// It lives under <c>/api/…</c> on purpose: the AAPanel vhost already proxies <c>location ^~ /api</c> to
/// this process, so the endpoint ships with the build and needs no nginx or panel change. Authentication,
/// permission codes and data scope are not re-implemented here — the tools call the same application
/// services as the controllers, and each service enforces its own permission, so a token that cannot see a
/// row in the UI cannot see it through MCP either.
/// </summary>
public static class OrbitMcpSetup
{
    /// <summary>Where the server is mounted. It rides the existing <c>location ^~ /api</c> proxy.</summary>
    public const string FullRoute = "/api/mcp";

    /// <summary><c>Orbit__Mcp__Enabled=false</c> in orbit.env turns the whole surface off.</summary>
    public static bool IsEnabled(IConfiguration configuration)
        => configuration.GetValue("Orbit:Mcp:Enabled", true);

    /// <summary>Every tool class the server exposes, scanned once for the demo guard below.</summary>
    private static readonly Type[] ToolTypes =
    [
        typeof(SessionTools),
        typeof(LeadTools),
        typeof(AccountTools),
        typeof(DealTools),
        typeof(ActivityTools),
        typeof(InsightTools),
        typeof(TeamTools),
        typeof(TelefonchyTools),
        typeof(MessagingTools)
    ];

    /// <summary>
    /// The tool names that change something, taken from the <c>ReadOnly</c> the tools already declare.
    /// <para>
    /// An MCP call arrives as POST to one endpoint, so the demo guard that works on HTTP verbs cannot tell
    /// <c>orbit_list_leads</c> from <c>orbit_create_lead</c> apart — and refusing every POST would turn the
    /// whole server unreadable. The annotation is what the tool author already knew, so the answer is read
    /// from the attribute instead of from a list that would drift.
    /// </para>
    /// </summary>
    public static IReadOnlySet<string> WriteTools { get; } = CollectWriteTools();

    /// <summary>
    /// Every name the server is built to answer <c>tools/list</c> with. Read from the same annotations, so the
    /// list a test can compare against what actually reached the container: a <c>WithTools</c> call that binds
    /// to the overload taking an *instance* registers none of them and the server never mentions it.
    /// </summary>
    public static IReadOnlySet<string> ToolNames { get; } = CollectToolNames();

    private static IEnumerable<(MethodInfo Method, McpServerToolAttribute Attribute)> AnnotatedTools()
    {
        const BindingFlags members = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

        return ToolTypes
            .SelectMany(type => type.GetMethods(members))
            .Select(method => (method, attribute: method.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(pair => pair.attribute is not null)
            .Select(pair => (pair.method, attribute: pair.attribute!));
    }

    private static HashSet<string> CollectWriteTools()
        => AnnotatedTools()
            .Where(pair => pair.Attribute is { ReadOnly: false })
            .Select(pair => pair.Attribute.Name ?? pair.Method.Name)
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> CollectToolNames()
        => AnnotatedTools()
            .Select(pair => pair.Attribute.Name ?? pair.Method.Name)
            .ToHashSet(StringComparer.Ordinal);

    public static IServiceCollection AddOrbitMcp(this IServiceCollection services, IConfiguration configuration)
    {
        if (!IsEnabled(configuration)) return services;

        // Built from the same configuration DI will hand out, so the flag agrees with the rest of the process.
        // It is read here rather than resolved because a request filter is composed during registration, before
        // the provider exists.
        var demo = new DemoMode(configuration);

        // HttpCurrentUser reads the principal off the ambient request, and the tool classes are built per
        // invocation, so the accessor has to be registered even where MVC has not already done it.
        services.AddHttpContextAccessor();

        services.AddMcpServer(options =>
            {
                options.ServerInfo = new ModelContextProtocol.Protocol.Implementation
                {
                    Name = "orbit-crm",
                    Title = "Orbit CRM",
                    Version = typeof(OrbitMcpSetup).Assembly.GetName().Version?.ToString(3) ?? "1.0",
                    Description = "Persian sales CRM: customers, people, leads, deals, calls, tasks and reports."
                };

                // Sent to every client at handshake, so the conventions travel with the server.
                options.ServerInstructions =
                    "Orbit CRM. Ids are GUIDs; the id strings returned by the list tools are what the detail and " +
                    "write tools take. Every date-time argument and result is UTC ISO-8601 (the screens show a " +
                    "Jalali calendar, the API does not) — convert before comparing with today. Amounts come in pairs: " +
                    "the value in the record's own currency plus *InDefault in the workspace currency. List tools cap " +
                    "at 50 rows; ask for the next page instead of a bigger one. Writes are limited by the caller's " +
                    "permission codes and data scope, exactly as in the web UI; a record outside the scope answers " +
                    "as not found. Errors carry a message in the language the API uses — pass it through as is.";

                // One DI scope per tool call, so ICurrentUser, the DbContext and the tenant of the token all
                // resolve against the request that asked for it.
                options.ScopeRequests = true;
            })
            // MapMcp is the streamable-HTTP endpoint, so the HTTP transport has to be registered for it;
            // WithTools on its own only wires the tool list.
            .WithHttpTransport()
            // The cast is load-bearing. `ToolTypes` is a Type[], and Type[] is also a perfect fit for the
            // generic `WithTools<TToolType>(builder, TToolType instance, options)` overload, which treats its
            // argument as an object holding [McpServerTool] methods — of a System.Type array there are none. That
            // binding is silent: the server starts, answers initialize, and reports no tools handler at all.
            // An array literal, which has no natural type to bind, was what the call took before.
            .WithTools((IEnumerable<Type>)ToolTypes, OrbitMcpJson.Options)
            // Without this, a rejected argument or a business rule reaches the client as
            // "An error occurred invoking 'orbit_list_leads'." and the caller can only guess. The three
            // exceptions the services throw all carry a human-readable reason, so they are passed through
            // as the tool error text; anything unexpected is left to the SDK, which logs it.
            .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, context) =>
            {
                // Ahead of the tool itself: a demo must not dial an SMS provider on the way to a refusal,
                // and here the tool name is known without running any of its argument checks.
                if (demo.Enabled && request.Params?.Name is { } tool && WriteTools.Contains(tool))
                {
                    return new ModelContextProtocol.Protocol.CallToolResult
                    {
                        IsError = true,
                        Content =
                        [
                            new ModelContextProtocol.Protocol.TextContentBlock
                            {
                                Text = $"{DemoMode.RefusalCode}: {demo.Notice}"
                            }
                        ]
                    };
                }

                try
                {
                    return await next(request, context);
                }
                catch (Exception ex) when (ex is DomainRuleException or NotFoundException or ForbiddenException)
                {
                    return new ModelContextProtocol.Protocol.CallToolResult
                    {
                        IsError = true,
                        Content =
                        [
                            new ModelContextProtocol.Protocol.TextContentBlock
                            {
                                Text = ex switch
                                {
                                    DomainRuleException rule => $"{rule.Code}: {rule.Message}",
                                    ForbiddenException forbidden => $"forbidden: {forbidden.Message}",
                                    _ => $"not_found: {ex.Message}"
                                }
                            }
                        ]
                    };
                }
            }));

        return services;
    }

    /// <summary>
    /// Maps the endpoint and makes its responses unbuffered. The GET side of streamable HTTP is a held-open
    /// SSE stream, and nginx buffers by default, so a client behind a proxy would sit on an empty response;
    /// <c>X-Accel-Buffering: no</c> tells it to pass bytes through as they are written.
    /// </summary>
    public static WebApplication MapOrbitMcp(this WebApplication app)
    {
        if (!IsEnabled(app.Configuration)) return app;

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(FullRoute))
            {
                context.Response.Headers["X-Accel-Buffering"] = "no";
                context.Response.Headers["Cache-Control"] = "no-cache, no-transform";
            }

            await next();
        });

        app.MapMcp(FullRoute).RequireAuthorization(Policies.SignIn);
        return app;
    }
}
