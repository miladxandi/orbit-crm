using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Orbit.Api.Filters;
using Orbit.Api.Mcp;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;
using Orbit.Infrastructure;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Data;
using Orbit.Infrastructure.Services;

namespace Orbit.Tests;

/// <summary>
/// The <c>IS_DEMO</c> switch on its own, with no database in the way: which spellings turn a deployment into a
/// showroom, how the single exception to it is opened and closed again, and what the two guards in the host
/// decide from that flag. The point of the first three tests is that nothing here can half-work: a variable
/// with a typo in it leaves a normal deployment, not one that quietly refuses every save.
/// </summary>
public sealed class DemoSwitchTests
{
    private static DemoMode Switch(string key, string? value) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build());

    [Theory]
    [InlineData("on")]
    [InlineData("ON")]
    [InlineData(" on ")]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("yes")]
    [InlineData("y")]
    [InlineData("da")]
    [InlineData("بله")]
    public void An_affirmative_makes_the_process_a_showroom(string value)
    {
        var demo = Switch(DemoMode.EnvironmentKey, value);

        Assert.True(demo.Enabled);
        Assert.False(demo.AllowsWrites);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("off")]
    [InlineData("0")]
    [InlineData("false")]
    [InlineData("one")]
    [InlineData("ture")]
    [InlineData("true1")]
    public void Anything_else_is_a_normal_deployment(string? value)
    {
        var demo = Switch(DemoMode.EnvironmentKey, value);

        Assert.False(demo.Enabled);
        Assert.True(demo.AllowsWrites);
    }

    [Fact]
    public void The_appsettings_key_is_the_twin_of_the_environment_variable()
    {
        Assert.True(Switch(DemoMode.ConfigKey, "on").Enabled);
        Assert.False(Switch(DemoMode.ConfigKey, "off").Enabled);

        // Both keys read the same process, so an operator who sets one of them gets a demo either way.
        Assert.True(new DemoMode(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DemoMode.EnvironmentKey] = "off",
            [DemoMode.ConfigKey] = "on"
        }).Build()).Enabled);
    }

    [Fact]
    public void A_system_scope_closes_back_to_refused_and_nesting_is_not_a_ratchet()
    {
        var demo = Switch(DemoMode.EnvironmentKey, "on");

        using (demo.AllowSystemWrites())
        {
            Assert.True(demo.AllowsWrites);

            using (demo.AllowSystemWrites()) Assert.True(demo.AllowsWrites);

            // The inner scope returning must not unlock the layer it was opened inside of either.
            Assert.True(demo.AllowsWrites);
        }

        Assert.False(demo.AllowsWrites);
    }

    [Fact]
    public void Disposing_a_scope_twice_does_not_unlock_the_layer_below()
    {
        var demo = Switch(DemoMode.EnvironmentKey, "on");
        var scope = demo.AllowSystemWrites();

        scope.Dispose();
        scope.Dispose();

        Assert.False(demo.AllowsWrites);
    }

    [Fact]
    public void A_deployment_that_is_not_a_demo_writes_even_inside_a_system_scope()
    {
        var demo = Switch(DemoMode.EnvironmentKey, "off");

        Assert.True(demo.AllowsWrites);
        using (demo.AllowSystemWrites()) Assert.True(demo.AllowsWrites);
    }

    [Fact]
    public void The_notice_and_the_refusal_code_are_the_ones_the_clients_and_docs_match_on()
    {
        Assert.Equal("demo_readonly", DemoMode.RefusalCode);
        Assert.Equal("این نسخه نمایشی است؛ در نسخه دمو هیچ چیز تغییر نمی‌کند.", DemoMode.RefusalNotice);
        Assert.Equal("نسخه نمایشی", DemoMode.BannerLabel);
        Assert.Equal("IS_DEMO", DemoMode.EnvironmentKey);
        Assert.Equal("Orbit:Demo:Enabled", DemoMode.ConfigKey);
    }

    // ------------------------------------------------------------------ the HTTP guard

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void A_demo_answers_a_write_before_the_controller_is_reached(string method)
    {
        var context = Request(method);
        new DemoReadOnlyFilter(Switch(DemoMode.EnvironmentKey, "on")).OnResourceExecuting(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        var error = Assert.IsType<ApiError>(result.Value);
        Assert.Equal(DemoMode.BannerLabel, error.Title);
        Assert.Equal(DemoMode.RefusalNotice, error.Detail);
        Assert.Equal(DemoMode.RefusalCode, error.Code);
    }

    /// <summary>
    /// The other door: a write that gets past the verb guard — an in-process call, a worker — is refused by the
    /// save guard as a business rule, and the envelope has to carry the same tag so a client sees one demo
    /// refusal rather than two shapes of it.
    /// </summary>
    [Fact]
    public void A_refused_save_answers_with_the_same_tag_as_a_refused_verb()
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var context = new ExceptionContext(action, [])
        {
            Exception = new DomainRuleException(DemoMode.RefusalNotice, DemoMode.RefusalCode)
        };

        new ApiErrorFilter(NullLogger<ApiErrorFilter>.Instance).OnException(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        var error = Assert.IsType<ApiError>(result.Value);
        Assert.Equal(DemoMode.RefusalCode, error.Code);
        Assert.Equal(DemoMode.RefusalNotice, error.Detail);
        Assert.True(context.ExceptionHandled);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public void A_demo_still_answers_every_read_so_forms_dialogs_and_exports_keep_working(string method)
    {
        var context = Request(method);
        new DemoReadOnlyFilter(Switch(DemoMode.EnvironmentKey, "on")).OnResourceExecuting(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Signing_in_is_the_command_a_demo_lets_through()
    {
        var context = Request("POST", new DemoWritesAllowedAttribute());
        new DemoReadOnlyFilter(Switch(DemoMode.EnvironmentKey, "on")).OnResourceExecuting(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void A_normal_deployment_refuses_no_verb_at_all()
    {
        foreach (var method in new[] { "POST", "PUT", "PATCH", "DELETE" })
        {
            var context = Request(method);
            new DemoReadOnlyFilter(Switch(DemoMode.EnvironmentKey, "off")).OnResourceExecuting(context);
            Assert.Null(context.Result);
        }
    }

    private static ResourceExecutingContext Request(string method, params object[] metadata)
    {
        // EndpointMetadata arrives as a fixed empty array, so the attributes the action would have carried are
        // handed over as a fresh list rather than appended to the one MVC left behind.
        var descriptor = new ActionDescriptor { EndpointMetadata = [.. metadata] };

        var action = new ActionContext(new DefaultHttpContext { Request = { Method = method } },
            new RouteData(), descriptor);

        // The two lists are what MVC would have composed for the request. The guard reads neither: it looks
        // at the verb and at the attributes on the action, which is all a demo refusal needs.
        return new ResourceExecutingContext(action, [], []);
    }

    // ------------------------------------------------------------------ the MCP guard

    [Fact]
    public void The_mcp_guard_refuses_the_write_tools_and_leaves_the_server_readable()
    {
        // An MCP call is one POST whatever it does, so this list is the only thing standing between a demo
        // and an AI client that fills the pipeline with invented rows.
        Assert.Contains("orbit_create_lead", OrbitMcpSetup.WriteTools);
        Assert.Contains("orbit_update_lead", OrbitMcpSetup.WriteTools);
        Assert.Contains("orbit_convert_lead", OrbitMcpSetup.WriteTools);
        Assert.Contains("orbit_assign_lead", OrbitMcpSetup.WriteTools);
        Assert.Contains("orbit_set_lead_status", OrbitMcpSetup.WriteTools);

        Assert.DoesNotContain("orbit_list_leads", OrbitMcpSetup.WriteTools);
        Assert.DoesNotContain("orbit_get_lead", OrbitMcpSetup.WriteTools);
    }

    [Fact]
    public void Every_tool_the_server_exposes_without_the_read_only_mark_is_refused_in_a_demo()
    {
        // The list comes from the annotations rather than from a hand-kept table, so a new write tool is
        // covered by the guard the moment it is written. A tool that forgot to declare ReadOnly is refused
        // too, which is the safe direction for a showroom.
        Assert.NotEmpty(OrbitMcpSetup.WriteTools);
        Assert.All(OrbitMcpSetup.WriteTools, name => Assert.StartsWith("orbit_", name));
    }

    [Fact]
    public void Registering_the_mcp_server_actually_hands_it_the_tools()
    {
        // The test above reads the tools off the types by reflection, which is the half that kept working while
        // the server had nothing to serve. WithTools also has an overload taking an *instance* whose methods are
        // the tools, and a Type[] variable matches it exactly — so the compiler picks that one, the server
        // starts, answers initialize, and reports no tools handler at all. No log, no exception, no tool.
        // Asking the container what it was actually handed is the only way to catch that from a test.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        var services = new ServiceCollection();
        services.AddOrbitMcp(configuration);

        var listed = services.BuildServiceProvider()
            .GetServices<McpServerTool>()
            .Select(tool => tool.ProtocolTool.Name)
            .ToList();

        // Two independent paths to the same list: the annotations on the tool classes, and whatever the SDK
        // actually took from the builder. The regression that inspired this made the second one empty while the
        // first stayed perfect, and the server said nothing about it.
        Assert.NotEmpty(listed);
        Assert.Equal<string>(
            OrbitMcpSetup.ToolNames.OrderBy(name => name, StringComparer.Ordinal),
            listed.OrderBy(name => name, StringComparer.Ordinal));
        Assert.Contains("orbit_list_leads", listed);
        Assert.Contains("orbit_create_lead", listed);
    }
}

/// <summary>
/// What the switch does to a running deployment, against the real provider and the dataset a demo is
/// published with. Four promises have to hold at the same time: nothing a visitor does lands, the screens
/// stay full, signing in still works, and the operator's own seed write gets through.
/// </summary>
public sealed class DemoModeTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new(demoData: true);

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private static IDemoMode On() => Configured(DemoMode.EnvironmentKey, "on");
    private static IDemoMode Off() => Configured(DemoMode.EnvironmentKey, "off");

    private static IDemoMode Configured(string key, string? value) => new DemoMode(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build());

    private static Lead Ghost(Guid ownerId) => new()
    {
        FullName = GhostName,
        OwnerId = ownerId,
        CurrencyCode = "IRR",
        CompanyName = "پیمان نمایشی",
    };

    /// <summary>One name for the record that must never appear in the table, whichever side of the switch the test is on.</summary>
    private const string GhostName = "سرنخی که هرگز نوشته نشد";

    /// <summary>Any 32-byte key will do: nothing here validates a token, it only mints one.</summary>
    private static readonly IOptions<AuthOptions> AuthConfig =
        Options.Create(new AuthOptions { SigningKey = new string('k', 64) });

    [Fact]
    public async Task A_demo_refuses_a_new_record_and_says_why_in_persian()
    {
        var db = _h.DemoDb(On());
        db.Leads.Add(Ghost(_h.AdminId));

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => db.SaveChangesAsync());

        Assert.Equal(DemoMode.RefusalCode, error.Code);
        Assert.Equal(DemoMode.RefusalNotice, error.Message);
        Assert.Equal(0, await _h.Db.Leads.CountAsync(l => l.FullName == GhostName));
    }

    [Fact]
    public async Task A_demo_refuses_an_update_and_a_delete_alike()
    {
        var db = _h.DemoDb(On());
        var deletedBefore = await _h.Db.Leads.IgnoreQueryFilters().CountAsync(l => l.IsDeleted);

        var lead = await db.Leads.FirstAsync();
        lead.Notes = "یادداشتی که ذخیره نمی‌شود";
        await Assert.ThrowsAsync<DomainRuleException>(() => db.SaveChangesAsync());

        // A delete reaches the guard as a Modified row, because the context soft-deletes before it saves.
        // Either way the visitor is refused, and the row is still there to be read afterwards.
        db.ChangeTracker.Clear();
        db.Leads.Remove(await db.Leads.FirstAsync());
        await Assert.ThrowsAsync<DomainRuleException>(() => db.SaveChangesAsync());

        Assert.Equal(0, await _h.Db.Leads.CountAsync(l => l.Notes == "یادداشتی که ذخیره نمی‌شود"));
        Assert.Equal(deletedBefore, await _h.Db.Leads.IgnoreQueryFilters().CountAsync(l => l.IsDeleted));
    }

    [Fact]
    public async Task A_refused_change_leaves_no_trace_of_itself_behind()
    {
        var db = _h.DemoDb(On());
        var auditBefore = await _h.Db.AuditLogs.CountAsync();
        var deliveryBefore = await _h.Db.WebhookDeliveries.CountAsync();

        db.Leads.Add(Ghost(_h.AdminId));
        await Assert.ThrowsAsync<DomainRuleException>(() => db.SaveChangesAsync());

        // The guard sits ahead of the audit interceptor on purpose: an audit screen must never describe a
        // write that was refused, and a queue must never hold an event for a record nobody created.
        Assert.Equal(auditBefore, await _h.Db.AuditLogs.CountAsync());
        Assert.Equal(deliveryBefore, await _h.Db.WebhookDeliveries.CountAsync());
    }

    [Fact]
    public async Task Reading_the_whole_showroom_still_works_behind_the_switch()
    {
        var db = _h.DemoDb(On());

        Assert.True(await db.Accounts.CountAsync() > 5);
        Assert.True(await db.Leads.CountAsync() > 5);
        Assert.True(await db.Opportunities.CountAsync() > 5);
        Assert.True(await db.Tasks.CountAsync() > 5);
        Assert.True(await db.Calls.CountAsync() > 5);
        Assert.True(await db.OutboundMessages.CountAsync() > 5);
        Assert.True(await db.WebhookDeliveries.CountAsync() > 5);
        Assert.True(await db.AuditLogs.CountAsync() > 5);
        Assert.True(await db.CurrencyRates.CountAsync() > 5);

        // The refusal is about persistence, not about the product: the same rows a signed-in desk sees are
        // here for a visitor who cannot change one of them.
        var funnel = await db.Opportunities.GroupBy(o => o.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        Assert.Contains(funnel, x => x.Key == OpportunityStatus.Won);
        Assert.Contains(funnel, x => x.Key == OpportunityStatus.Lost);
    }

    [Fact]
    public async Task Signing_in_is_the_one_write_a_demo_persists()
    {
        var demo = On();
        var db = _h.DemoDb(demo);

        var response = await Auth(db, demo)
            .LoginAsync(new LoginRequest { UserNameOrEmail = "هرکسی", Password = "iknownothing" }, "test");

        Assert.False(string.IsNullOrWhiteSpace(response.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(response.RefreshToken));
        Assert.Equal(1, await db.RefreshTokens.CountAsync(t => t.UserId == response.User.Id));

        // The visitor proved nothing, so the seat came from the role picker rather than from a password.
        Assert.Equal(UserRole.SalesRepresentative, response.User.Role);
    }

    [Theory]
    [InlineData("administrator", UserRole.Administrator)]
    [InlineData("manager", UserRole.SalesManager)]
    [InlineData("representative", UserRole.SalesRepresentative)]
    [InlineData(null, UserRole.SalesRepresentative)]
    public async Task The_role_on_the_login_screen_decides_the_seat(string? requested, UserRole expected)
    {
        var demo = On();
        var response = await Auth(_h.DemoDb(demo), demo)
            .LoginAsync(new LoginRequest { UserNameOrEmail = "یک مهمان", DemoRole = requested }, "test");

        Assert.Equal(expected, response.User.Role);
    }

    [Fact]
    public async Task Typing_a_real_name_takes_that_account_instead_of_the_chosen_role()
    {
        var demo = On();
        var db = _h.DemoDb(demo);

        var response = await Auth(db, demo)
            .LoginAsync(new LoginRequest { UserNameOrEmail = "alex.morgan", DemoRole = "representative" }, "test");

        Assert.Equal("alex.morgan", response.User.UserName);
        Assert.Equal(UserRole.SalesManager, response.User.Role);
    }

    [Fact]
    public async Task A_demo_tells_the_login_screen_so_it_can_drop_the_password_field()
    {
        var demo = On();
        var info = await Auth(_h.DemoDb(demo), demo).InfoAsync();

        Assert.True(info.Demo);
        Assert.Equal(DemoMode.RefusalNotice, info.DemoNotice);

        var normal = Auth(_h.DemoDb(Off()), Off());
        Assert.False((await normal.InfoAsync()).Demo);
        Assert.Null((await normal.InfoAsync()).DemoNotice);
    }

    [Fact]
    public async Task A_demo_login_leaves_no_audit_row_because_a_demo_has_no_trail_to_fill()
    {
        var demo = On();
        var db = _h.DemoDb(demo);
        var before = await db.AuditLogs.CountAsync();

        await Auth(db, demo).LoginAsync(new LoginRequest { UserNameOrEmail = "مهمان", Password = "هرچیز" }, "test");

        Assert.Equal(before, await _h.Db.AuditLogs.CountAsync());
    }

    [Fact]
    public async Task The_operator_own_seed_write_gets_through_and_the_guard_closes_after_it()
    {
        var demo = On();
        var db = _h.DemoDb(demo);

        using (demo.AllowSystemWrites())
        {
            db.Leads.Add(Ghost(_h.AdminId));
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await _h.Db.Leads.CountAsync(l => l.FullName == GhostName));

        // The scope is ambient, so the very next request-path save in the same process is refused again:
        // opening it for the first boot does not leave the showroom unlocked.
        db.ChangeTracker.Clear();
        db.Leads.Add(Ghost(_h.AdminId));
        await Assert.ThrowsAsync<DomainRuleException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task The_seeder_runs_behind_the_switch_on_a_database_it_already_filled()
    {
        var demo = On();
        var db = _h.DemoDb(demo);

        using (demo.AllowSystemWrites())
        {
            await new DbSeeder(db).RunAsync(true, NullLogger.Instance, CancellationToken.None);
        }

        Assert.Equal(6, await db.Users.CountAsync());
    }

    [Fact]
    public async Task The_same_instance_with_the_switch_off_writes_normally_and_checks_the_password()
    {
        var demo = Off();
        var db = _h.DemoDb(demo);

        var ghost = Ghost(_h.AdminId);
        db.Leads.Add(ghost);
        await db.SaveChangesAsync();
        Assert.Equal(1, await _h.Db.Leads.CountAsync(l => l.FullName == GhostName));

        // The audit trail comes back with the switch, which is the other half of what a demo gives up.
        Assert.NotNull(await _h.Db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a =>
            a.EntityType == "Lead" && a.EntityId == ghost.Id && a.Action == "create"));

        // The other half of the same proof: a normal deployment never hands out a session for a wrong
        // password, no matter how harmless the name on the form looks.
        await Assert.ThrowsAsync<ForbiddenException>(() => Auth(db, demo)
            .LoginAsync(new LoginRequest { UserNameOrEmail = "admin", Password = "nonsense" }, "test"));
    }

    /// <summary>
    /// The service exactly as the API builds it per request. The actor is the deployment's own, because a
    /// visitor has none yet: only the session row this writes is exempt inside the save guard.
    /// </summary>
    private AuthService Auth(OrbitDbContext db, IDemoMode demo) => new(db, _h.SystemActor(),
        new TokenService(AuthConfig), demo, AuthConfig);
}
