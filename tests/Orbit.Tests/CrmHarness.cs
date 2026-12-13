using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;
using Orbit.Infrastructure;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Data;
using Orbit.Infrastructure.Fx;
using Orbit.Infrastructure.Messaging;
using Orbit.Infrastructure.Services;
using Orbit.Infrastructure.Webhooks;

namespace Orbit.Tests;

/// <summary>
/// A private MySQL schema per test. The suite runs the real services against the real provider on
/// purpose: soft-delete filters, unique indexes, decimal money columns and generated keys are part of
/// the behaviour under test, and an in-memory stand-in would quietly pass on all of them.
/// The schema is created from the model and seeded with the production baseline, then dropped, so a test
/// never reads another test's data. <c>demoData: true</c> additionally writes the fictional dataset a demo
/// deployment ships with, which is the only way a test can see the rows the showroom is built on.
/// </summary>
public sealed class CrmHarness(bool demoData = false) : IAsyncLifetime
{
    private static int counter;
    // The process id is part of the name because a static counter restarts at one: two `dotnet test` runs alive
    // at the same moment — a full suite and a focused one, or a host that never finished dying — would otherwise
    // be handed the same schema and one would drop it while the other was still writing.
    private readonly string schema = $"orbit_crm_test_{Environment.ProcessId}_{Interlocked.Increment(ref counter)}";
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly List<OrbitDbContext> mirrors = [];
    private OrbitDbContext? context;

    /// <summary>
    /// The user the context itself acts as. The service factories set it, so the identity the audit
    /// interceptor stamps is the one the service enforced, like one request scope in the API.
    /// </summary>
    private ICurrentUser? acting;

    public OrbitDbContext Db => context ?? throw new InvalidOperationException("پایگاه داده آزمون آماده نشده است.");

    public Guid AdminId { get; private set; }
    public Guid ManagerId { get; private set; }
    public Guid RepId { get; private set; }
    public Guid OtherRepId { get; private set; }

    /// <summary>Seeded stage ids by name, so a test never hardcodes a guid.</summary>
    public Dictionary<string, Guid> Stages { get; } = new(StringComparer.Ordinal);

    public Guid NewAccountSourceId { get; private set; }

    /// <summary>
    /// The recorder wired into the audit interceptor's <see cref="ISystemEventLog"/> slot. Off unless a test
    /// turns it on, so the other suites see the same saves they always did.
    /// </summary>
    public RecordingSystemEventLog SystemEvents { get; } = new();

    public async Task InitializeAsync()
    {
        // The interceptor reads its endpoint snapshot through this, exactly as the host does through DI.
        var endpoints = new WebhookEndpointDirectory(cache,
            async ct => await Db.WebhookEndpoints.AsNoTracking().Where(x => x.IsActive).ToListAsync(ct));

        var options = new DbContextOptionsBuilder<OrbitDbContext>()
            // The same strategy the deployment runs on (OrbitServices.AddOrbitData). Without the retry an
            // operation that opens its own transaction works here and throws in production, because a retrying
            // strategy only permits a transaction it handed out itself.
            .UseMySQL(ConnectionString(schema), mysql => mysql.EnableRetryOnFailure(3))
            .AddInterceptors(new AuditSaveChangesInterceptor(new Forward(this), endpoints,
                NullLogger<AuditSaveChangesInterceptor>.Instance, SystemEvents))
            .Options;

        context = new OrbitDbContext(options, new Forward(this));
        // A guard on the comment above: should the retry ever disappear here, every transactional path in these
        // tests quietly stops covering what the deployment runs, and the suite still goes green.
        if (!context.Database.CreateExecutionStrategy().GetType().Name.Contains("Retrying", StringComparison.Ordinal))
            throw new InvalidOperationException("پایگاه داده آزمون باید همان استراتژی تلاش مجدد سرور را داشته باشد.");

        // Drop before create. A run that died mid-test leaves its schema behind, process ids do get reused, and
        // EnsureCreated then finds a database, skips the tables it never made, and the test that lands on the
        // number fails with "table doesn't exist" for a reason that has nothing to do with the code under test.
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();

        await new DbSeeder(context).RunAsync(demoData, NullLogger.Instance, CancellationToken.None);

        var users = await context.Users.AsNoTracking().ToListAsync(CancellationToken.None);
        AdminId = Id(users, "admin");
        ManagerId = Id(users, "alex.morgan");
        RepId = Id(users, "jamie.rivera");
        OtherRepId = Id(users, "sam.wilson");

        var stages = await context.PipelineStages.AsNoTracking().ToListAsync(CancellationToken.None);
        foreach (var stage in stages) Stages[stage.Name] = stage.Id;

        var sources = await context.LeadSources.AsNoTracking().ToListAsync(CancellationToken.None);
        NewAccountSourceId = sources[0].Id;
    }

    public async Task DisposeAsync()
    {
        foreach (var mirror in mirrors) await mirror.DisposeAsync();
        mirrors.Clear();

        if (context is not null)
        {
            await context.Database.EnsureDeletedAsync(CancellationToken.None);
            await context.DisposeAsync();
        }

        cache.Dispose();
    }

    /// <summary>
    /// A context over the same schema, standing behind the demo switch the caller hands it. Both interceptors
    /// are attached in the order <c>OrbitServices</c> registers them — guard first, so a refused save never
    /// reaches the audit trail or the outbox — and the harness disposes it before dropping the schema.
    /// </summary>
    public OrbitDbContext DemoDb(IDemoMode demo)
    {
        if (context is null) throw new InvalidOperationException("پایگاه داده آزمون آماده نشده است.");

        var options = new DbContextOptionsBuilder<OrbitDbContext>()
            .UseMySQL(ConnectionString(schema), mysql => mysql.EnableRetryOnFailure(3))
            .AddInterceptors(new DemoWriteGuardInterceptor(demo),
                new AuditSaveChangesInterceptor(new Forward(this), HookEndpoints(),
                    NullLogger<AuditSaveChangesInterceptor>.Instance, SystemEvents, demo))
            .Options;

        var db = new OrbitDbContext(options, new Forward(this));
        mirrors.Add(db);
        return db;
    }

    private static string ConnectionString(string database)
    {
        var configured = Environment.GetEnvironmentVariable("ORBIT_TEST_CONNECTION")
            ?? "server=127.0.0.1;port=3306;uid=root;pwd=;charset=utf8mb4;database=orbit_crm;";
        return SwapDatabase(configured, database);
    }

    /// <summary>Only the database name changes, so the credentials stay exactly as the operator set them.</summary>
    internal static string SwapDatabase(string connectionString, string database)
    {
        var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.TrimStart().StartsWith("database=", StringComparison.OrdinalIgnoreCase)
                ? "database=" + database
                : p.Trim())
            .ToList();

        if (!parts.Any(p => p.StartsWith("database=", StringComparison.OrdinalIgnoreCase)))
            parts.Add("database=" + database);

        return string.Join(';', parts) + ";";
    }

    /// <summary>Defers to whatever identity the test is acting as, the way the DI scope does.</summary>
    private sealed class Forward(CrmHarness owner) : ICurrentUser
    {
        private ICurrentUser Target => owner.acting ?? new Actor(
            owner.AdminId, "system", "سامانه", UserRole.Administrator, []);

        public Guid? UserId => Target.UserId;
        public string UserName => Target.UserName;
        public string DisplayName => Target.DisplayName;
        public UserRole Role => Target.Role;
        public bool IsAuthenticated => Target.IsAuthenticated;
        public DataScope Scope => Target.Scope;
        public IReadOnlyCollection<Guid> TeamOwnerIds => Target.TeamOwnerIds;
        public bool Has(string permission) => Target.Has(permission);
    }

    private static Guid Id(List<User> users, string userName)
        => users.Single(u => u.UserName == userName).Id;

    // ------------------------------------------------------------------ actors

    /// <summary>An actor used only for seeding, before any test identity exists.</summary>
    public ICurrentUser SystemActor() => new Actor(AdminId, "admin", "مدیر سیستم", UserRole.Administrator, []);

    /// <summary>Rebuilds what the API puts on the wire: role defaults plus the role's data scope.</summary>
    public ICurrentUser As(string userName)
    {
        var user = Db.Users.AsNoTracking().Single(u => u.UserName == userName);
        var team = Db.Users.AsNoTracking().Where(u => u.ManagerId == user.Id).Select(u => u.Id).ToList();
        return new Actor(user.Id, user.UserName, user.DisplayName, user.Role, team);
    }

    /// <summary>An actor whose permissions are spelled out, for testing an override or a revoked grant.</summary>
    public static ICurrentUser Acting(Guid userId, UserRole role, params string[] permissions)
        => new Actor(userId, "actor", "کاربر آزمون", role, [], permissions);

    /// <summary>Points the context, and therefore the audit trail, at the caller under test.</summary>
    private ICurrentUser Using(ICurrentUser user)
    {
        acting = user;
        return user;
    }

    public ILeadService Leads(ICurrentUser user) => new LeadService(Db, Using(user), Money());
    public IAccountService Accounts(ICurrentUser user) => new AccountService(Db, Using(user), Money());
    public IContactService Contacts(ICurrentUser user) => new ContactService(Db, Using(user), Money());
    public IRelationshipService Relationships(ICurrentUser user) => new RelationshipService(Db, Using(user));
    public IOpportunityService Opportunities(ICurrentUser user) => new OpportunityService(Db, Using(user), Money());
    public ICallService Calls(ICurrentUser user) => new CallService(Db, Using(user));
    public ITaskService Tasks(ICurrentUser user) => new TaskService(Db, Using(user));
    public IActivityService Activities(ICurrentUser user) => new ActivityService(Db, Using(user));
    public INoteService Notes(ICurrentUser user) => new NoteService(Db, Using(user));
    public IReportService Reports(ICurrentUser user) => new ReportService(Db, Using(user), Money());
    public ITeamService Team(ICurrentUser user) => new TeamService(Db, Using(user), Money());
    public IDashboardService Dashboard(ICurrentUser user) => new DashboardService(Db, Using(user), Money());

    public IApiKeyService ApiKeys(ICurrentUser user) => new ApiKeyService(Db, Using(user), Keys());

    /// <summary>
    /// The resolver the API runs per request, over the same cache the services write through, so a
    /// revocation in one call is visible in the next.
    /// </summary>
    public ApiKeyAuthenticator Keys() => new(Db, cache);

    /// <summary>Seeds a key whose raw value the test already knows, for states the service will not hand out.</summary>
    public async Task<(ApiKey Row, string Raw)> SeedKeyAsync(Guid ownerId, string raw, DateTime? expiresAtUtc = null,
        DateTime? revokedAtUtc = null)
    {
        var row = new ApiKey
        {
            UserId = ownerId,
            Name = "کلید آزمون",
            TokenHash = Orbit.Infrastructure.Auth.ApiKeyAuthenticator.Hash(raw),
            Prefix = raw[..Math.Min(12, raw.Length)],
            ExpiresAtUtc = expiresAtUtc,
            RevokedAtUtc = revokedAtUtc,
            CreatedByIp = "test"
        };

        Db.ApiKeys.Add(row);
        await Db.SaveChangesAsync(CancellationToken.None);
        return (row, raw);
    }

    /// <summary>Each actor gets its own converter: the rate table is cached per consumer, as in the API.</summary>
    private IMoneyConverter Money() => new MoneyConverter(Db, cache);

    // ------------------------------------------------------------------ webhooks

    /// <summary>The snapshot the audit interceptor reads, over the same cache so an invalidate is seen.</summary>
    public WebhookEndpointDirectory HookEndpoints() => new(cache,
        async ct => await Db.WebhookEndpoints.AsNoTracking().Where(x => x.IsActive).ToListAsync(ct));

    /// <summary>
    /// The queue drainer over a sender the test controls: backoff, dead-lettering and signing are proven
    /// without a listening port.
    /// </summary>
    public WebhookDispatch Dispatch(IWebhookSender sender, bool enabled = true, bool allowInsecure = false)
        => new(Db, sender, HookConfig(enabled, allowInsecure), NullLogger<WebhookDispatch>.Instance);

    public IWebhookService Webhooks(ICurrentUser user, IWebhookSender? sender = null, bool allowInsecure = false)
        => new WebhookService(Db, Using(user), HookConfig(true, allowInsecure),
            Dispatch(sender ?? new RefusingSender(), allowInsecure: allowInsecure), HookEndpoints());

    /// <summary>Queued rows for one endpoint, newest first, straight from the table.</summary>
    public List<WebhookDelivery> RawDeliveries(Guid? endpointId = null)
        => Db.WebhookDeliveries.AsNoTracking()
            .Where(x => endpointId == null || x.EndpointId == endpointId)
            .OrderByDescending(x => x.CreatedAtUtc).ToList();

    private static IConfiguration HookConfig(bool enabled, bool allowInsecure) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Orbit:Integrations:Webhooks:Enabled"] = enabled ? "true" : "false",
            ["Orbit:Integrations:Webhooks:AllowInsecure"] = allowInsecure ? "true" : "false"
        }).Build();

    /// <summary>A receiver that never answers, for the paths where an attempt must fail.</summary>
    public sealed class RefusingSender : IWebhookSender
    {
        public Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken ct = default)
            => Task.FromResult(WebhookSendResult.Fail(null, "ارسال نشد."));
    }

    // ------------------------------------------------------------------ messaging

    /// <summary>
    /// One messaging rig per test: a store, two provider fakes and the three movers (dispatch, the status
    /// poll, the webhook ingestor) over the same schema. A test can then follow one row from the composer
    /// through the provider call to the delivery report on the card, without a listening port.
    /// </summary>
    public MessagingRig Messaging(ICurrentUser user, FakeSms? sms = null, FakeEmail? email = null,
        string? publicBaseUrl = "https://orbit.test", string? integrationsBaseUrl = null)
        => new(Db, Using(user), new MessagingStore(Db), sms ?? new FakeSms(), email ?? new FakeEmail(),
            publicBaseUrl, integrationsBaseUrl);

    public sealed class MessagingRig
    {
        public MessagingRig(OrbitDbContext db, ICurrentUser user, MessagingStore store, FakeSms sms,
            FakeEmail email, string? publicBaseUrl, string? integrationsBaseUrl)
        {
            Store = store;
            Sms = sms;
            Email = email;
            Dispatch = new MessageDispatch(db, store, sms, email, NullLogger<MessageDispatch>.Instance);
            Poll = new SmsStatusPoll(db, store, sms, NullLogger<SmsStatusPoll>.Instance);
            Ingestor = new MessagingIngestor(db, store, email, NullLogger<MessagingIngestor>.Instance);
            Service = new MessagingService(db, user, store, Dispatch, Poll, sms, email,
                Config(publicBaseUrl, integrationsBaseUrl));
        }

        public MessagingStore Store { get; }
        public FakeSms Sms { get; }
        public FakeEmail Email { get; }
        public MessageDispatch Dispatch { get; }
        public SmsStatusPoll Poll { get; }
        public MessagingIngestor Ingestor { get; }
        public IMessagingService Service { get; }

        /// <summary>
        /// Both host keys a deployment can carry. A null means the key is absent, which is the whole point for
        /// the webhook tests: a server deployed for Telefonchy already has the second one and nothing else.
        /// </summary>
        private static IConfiguration Config(string? publicBaseUrl, string? integrationsBaseUrl)
        {
            var values = new Dictionary<string, string?>();
            if (publicBaseUrl is not null) values["Orbit:PublicBaseUrl"] = publicBaseUrl;
            if (integrationsBaseUrl is not null) values["Orbit:Integrations:PublicBaseUrl"] = integrationsBaseUrl;

            return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        }
    }

    /// <summary>
    /// sms.ir as a test controls it. The interesting parts are the text it was handed (paragraphs and all),
    /// which number got which message id, and the delivery state the poll will read back.
    /// </summary>
    public sealed class FakeSms : ISmsIrGateway
    {
        private long sequence = 5000;

        public List<string> Lines { get; } = ["02100000000"];

        public List<(string Text, IReadOnlyList<string> Mobiles, DateTime? SendAtUtc)> Packs { get; } = [];

        public List<string> DeletedPacks { get; } = [];

        /// <summary>Number to the id the provider minted, so a report can be filed by number.</summary>
        public Dictionary<string, long> SentTo { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<long, SmsMessageStatus> Statuses { get; } = [];

        public decimal PackCost { get; set; } = 4_500m;

        /// <summary>Set to make the next send answer like a provider that refused.</summary>
        public Exception? FailSend { get; set; }

        public string LastText => Packs.Count == 0 ? string.Empty : Packs[^1].Text;

        public Task<IReadOnlyList<string>> GetLinesAsync(SmsIrCredentials cred, CancellationToken ct)
            => Task.FromResult((IReadOnlyList<string>)Lines);

        public Task<SmsBulkReceipt> SendBulkAsync(SmsIrCredentials cred, string messageText,
            IReadOnlyList<string> mobiles, DateTime? sendAtUtc, CancellationToken ct)
        {
            if (FailSend is { } failure) throw failure;

            Packs.Add((messageText, mobiles, sendAtUtc));
            var ids = mobiles.Select(mobile =>
            {
                var id = ++sequence;
                SentTo[mobile] = id;
                return (long?)id;
            }).ToList();

            return Task.FromResult(new SmsBulkReceipt($"pack-{sequence}", ids, PackCost));
        }

        public Task<SmsMessageStatus?> GetMessageStatusAsync(SmsIrCredentials cred, long messageId,
            CancellationToken ct)
            => Task.FromResult(Statuses.TryGetValue(messageId, out var status) ? status : null);

        public Task<SmsPackDeletion> DeletePackAsync(SmsIrCredentials cred, string packId, CancellationToken ct)
        {
            DeletedPacks.Add(packId);
            return Task.FromResult(new SmsPackDeletion(1, 1));
        }

        /// <summary>Queue what the operator's poll will find. 1 is «رسیده به گوشی».</summary>
        public void Report(string mobile, int? deliveryState, decimal? cost = null, DateTime? deliveredAtUtc = null)
        {
            if (!SentTo.TryGetValue(mobile, out var id))
                throw new InvalidOperationException($"شمارهٔ {mobile} در هیچ بسته‌ای ارسال نشده است.");

            Statuses[id] = new SmsMessageStatus(id, mobile, deliveryState,
                deliveredAtUtc ?? DateTime.UtcNow, cost ?? PackCost, DateTime.UtcNow, Lines[0]);
        }
    }

    /// <summary>
    /// Resend as a test controls it: the id each send mints, and whether a push is accepted as signed, which
    /// is the only way an email's status can ever move.
    /// </summary>
    public sealed class FakeEmail : IResendGateway
    {
        private int sequence;

        public List<(string[] To, string Subject, string? Text, string? Html, string? IdempotencyKey, string Id)> Sends { get; } = [];

        public List<string> DeletedWebhooks { get; } = [];

        public string[] Domains { get; set; } = ["example.test"];

        public bool SignatureOk { get; set; } = true;

        public Exception? FailSend { get; set; }

        public (string? Text, string? Html) LastBody => Sends.Count == 0
            ? (null, null)
            : (Sends[^1].Text, Sends[^1].Html);

        public Task<ResendSendReceipt> SendAsync(ResendCredentials cred, string[] to, string subject, string? text,
            string? html, string? idempotencyKey, CancellationToken ct)
        {
            if (FailSend is { } failure) throw failure;

            var id = $"re_{++sequence}";
            Sends.Add((to, subject, text, html, idempotencyKey, id));
            return Task.FromResult(new ResendSendReceipt(id));
        }

        public Task<IReadOnlyList<string>> GetDomainsAsync(ResendCredentials cred, CancellationToken ct)
            => Task.FromResult((IReadOnlyList<string>)Domains);

        public Task<ResendWebhookReceipt> CreateWebhookAsync(ResendCredentials cred, string url, string[] events,
            string name, CancellationToken ct)
            => Task.FromResult(new ResendWebhookReceipt("wh_test", "whsec_abcdefghijklmnopqrstuvwxyz", url));

        public Task<IReadOnlyList<ResendWebhookReceipt>> ListWebhooksAsync(ResendCredentials cred,
            CancellationToken ct)
            => Task.FromResult((IReadOnlyList<ResendWebhookReceipt>)[new ResendWebhookReceipt("wh_test", null, null)]);

        public Task DeleteWebhookAsync(ResendCredentials cred, string id, CancellationToken ct)
        {
            DeletedWebhooks.Add(id);
            return Task.CompletedTask;
        }

        public bool VerifyWebhook(string signingSecret, string? svixId, string? svixTimestamp,
            string? svixSignature, string rawBody, TimeSpan tolerance) => SignatureOk;
    }

    /// <summary>Reads a message row straight from the table, to prove what the send actually persisted.</summary>
    public Task<OutboundMessage> RawMessage(Guid id)
        => Db.OutboundMessages.AsNoTracking().SingleAsync(m => m.Id == id, CancellationToken.None);

    public List<OutboundMessageEvent> RawMessageEvents(Guid messageId)
        => Db.OutboundMessageEvents.AsNoTracking().Where(e => e.MessageId == messageId).ToList();

    // ------------------------------------------------------------------ live rates

    /// <summary>
    /// A rate feed the test controls. Everything downstream of the HTTP read — the rebase maths, the history
    /// rows, the mirrored rate — is what these tests are about, so no test needs a listening port.
    /// </summary>
    public sealed class FakeFeed : IFxRateProvider
    {
        private readonly Dictionary<string, decimal>? unitsPerBase;

        private FakeFeed(Dictionary<string, decimal>? units, string label)
        {
            unitsPerBase = units;
            SourceLabel = label;
        }

        /// <summary>A feed that answers nothing, i.e. is down.</summary>
        public static FakeFeed Down() => new(null, "open.er-api.com");

        public static FakeFeed With(Dictionary<string, decimal> unitsPerBase, string label = "open.er-api.com")
            => new(unitsPerBase, label);

        public string SourceLabel { get; }
        public string? QuoteNote => null;
        public int Calls { get; private set; }

        public Task<FxQuote?> GetAsync(string baseCode, CancellationToken ct = default)
        {
            Calls++;
            FxQuote? quote = unitsPerBase is null ? null : new FxQuote(baseCode, DateTime.UtcNow, unitsPerBase);
            return Task.FromResult(quote);
        }
    }

    /// <summary>
    /// A USD-based table shaped like the default feed's answer, with the workspace default in it. The numbers are
    /// the ones open.er-api.com actually returned on 2026-12-08, so a test reads like the real call.
    /// </summary>
    public static Dictionary<string, decimal> UsdQuote(decimal irr = 1_855_090.788288m, decimal eur = 0.920296m,
        decimal aed = 3.6725m, decimal gbp = 0.76957m, decimal cny = 6.679703m) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = 1m, ["IRR"] = irr, ["EUR"] = eur, ["AED"] = aed, ["GBP"] = gbp, ["CNY"] = cny
        };

    public FxRateSync Fx(IFxRateProvider provider) => new(Db, NoHttp.Instance, cache, null, provider, null);

    public ISettingsService Settings(ICurrentUser user, IFxRateProvider? provider = null)
        => new SettingsService(Db, Using(user), Money(), cache,
            Fx(provider ?? FakeFeed.With(UsdQuote())));

    /// <summary>Never handed a real client: the tests inject the feed itself.</summary>
    private sealed class NoHttp : IHttpClientFactory
    {
        public static readonly NoHttp Instance = new();

        public HttpClient CreateClient(string name)
            => throw new InvalidOperationException("آزمون نرخ ارز نباید به شبکه برود.");
    }

    /// <summary>Reads a row straight from the table, bypassing the service, to prove what was persisted.</summary>
    public Task<Lead> RawLead(Guid id)
        => Db.Leads.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == id, CancellationToken.None);

    public Task<Account> RawAccount(Guid id)
        => Db.Accounts.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == id, CancellationToken.None);

    public Task<Opportunity> RawOpportunity(Guid id)
        => Db.Opportunities.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == id, CancellationToken.None);

    public Task<Call> RawCall(Guid id)
        => Db.Calls.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == id, CancellationToken.None);

    public Task<TaskItem> RawTask(Guid id)
        => Db.Tasks.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.Id == id, CancellationToken.None);

    /// <summary>
    /// Timeline rows, straight from the table. Activity rows point at their subject through a nullable
    /// foreign key, so the caller supplies which one to match.
    /// </summary>
    public List<Activity> RawActivities(Expression<Func<Activity, bool>> predicate)
        => Db.Activities.AsNoTracking().Where(predicate).ToList();

    public int StageCount() => Db.PipelineStages.AsNoTracking().Count();

    /// <summary>The first stage of the default pipeline, used as a neutral "open" target.</summary>
    public Guid FirstOpenStage() => Stages["سرنخ جدید"];

    public Guid WonStage() => Stages["برده"];

    public Guid LostStage() => Stages["باخته"];

    public Guid NegotiationStage() => Stages["مذاکره"];

    /// <summary>
    /// Stands in for the JWT the API issues: role, name and either the role's default permission set
    /// or an explicit one. Everything else (scope, team) is derived exactly like HttpCurrentUser does.
    /// </summary>
    private sealed class Actor(
        Guid userId,
        string userName,
        string displayName,
        UserRole role,
        IReadOnlyCollection<Guid> team,
        string[]? permissions = null) : ICurrentUser
    {
        public Guid? UserId { get; } = userId;
        public string UserName { get; } = userName;
        public string DisplayName { get; } = displayName;
        public UserRole Role { get; } = role;
        public bool IsAuthenticated => true;
        public DataScope Scope => DataScopes.For(role);
        public IReadOnlyCollection<Guid> TeamOwnerIds => team;

        public bool Has(string permission)
            => permissions is null ? Permissions.IsAllowed(role, permission) : permissions.Contains(permission);
    }
}
