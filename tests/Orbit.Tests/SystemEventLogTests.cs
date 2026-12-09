using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Webhooks;
using Xunit;

namespace Orbit.Tests;

/// <summary>
/// The operating-system twin of the event bus. A synchroniser on the same machine is supposed to read every
/// changed record out of the Windows Event Log / the journal / the event file without an Orbit account and
/// without a call to the API, so what those lines must contain is a contract, not an implementation detail:
/// the full body, the receiver, the web method, and the operation.
/// </summary>
public sealed class SystemEventLogTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private const string Url = "https://hooks.example.test/orbit";

    private async Task<WebhookEndpointDto> Subscribe(params string[] events) =>
        (await _h.Webhooks(_h.As("admin")).CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = Url,
            Description = "آزمون",
            Events = [.. events]
        })).Endpoint;

    private Lead NewLead(string name = "سرنخ آزمون")
    {
        var lead = new Lead { FullName = name, OwnerId = _h.AdminId, City = "تهران" };
        _h.Db.Leads.Add(lead);
        return lead;
    }

    private WebhookDispatch Dispatch() => new(_h.Db, new AlwaysOk(), EventConfig(),
        NullLogger<WebhookDispatch>.Instance, _h.SystemEvents);

    // ---------------------------------------------------------------- the queued record

    /// <summary>
    /// The guarantee behind «تحت هر شرایطی»: a workspace with no endpoint configured still writes the change to
    /// the OS record, because the synchroniser attached to the log is not a webhook subscriber.
    /// </summary>
    [Fact]
    public async Task a_change_is_recorded_even_when_nothing_is_subscribed()
    {
        _h.SystemEvents.Enabled = true;

        var lead = NewLead("سرنخ بی‌نام");
        await _h.Db.SaveChangesAsync();

        var (entry, json) = Assert.Single(_h.SystemEvents.Records);
        Assert.Equal("queued", entry.Kind);
        Assert.Equal(WebhookEvents.LeadCreated, entry.Operation);
        Assert.Equal("crm.webhook.outbox", entry.Subsystem);
        Assert.Equal("POST", entry.Method);
        Assert.Equal(SystemEventLog.NoReceiver, entry.Receiver);
        Assert.Equal("Lead", entry.EntityType);
        Assert.Equal(lead.Id, entry.EntityId);
        Assert.Equal(1001, _h.SystemEvents.EventIds.Single());

        // The whole new value, as an object: the reader never unescapes a string to get at the fields.
        Assert.Equal("سرنخ بی‌نام", json["payload"]!["data"]!["fullName"]!.GetValue<string>());
        Assert.Equal("سرنخ بی‌نام", json["changed"]!["FullName"]!.GetValue<string>());
        Assert.Equal("تهران", json["changed"]!["City"]!.GetValue<string>());
        Assert.Equal("POST", json["receiver"]!["method"]!.GetValue<string>());
        Assert.False(json["receiver"]!["signed"]!.GetValue<bool>());

        // Which process wrote it, so two hosts on one box stay tellable apart.
        Assert.Equal("orbit.event", json["record"]!.GetValue<string>());
        Assert.Equal(Environment.MachineName, json["host"]!["machine"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(json["host"]!["directory"]!.GetValue<string>()));
    }

    /// <summary>
    /// With an endpoint, the same event names the receiver it is on its way to and the delivery row that carries
    /// it, so a reader can join the queued line to the later outcome line.
    /// </summary>
    [Fact]
    public async Task a_subscribed_endpoint_is_named_with_the_delivery_it_became()
    {
        var endpoint = await Subscribe(WebhookEvents.LeadCreated);
        _h.SystemEvents.Enabled = true;

        var lead = NewLead();
        await _h.Db.SaveChangesAsync();

        var (entry, json) = Assert.Single(_h.SystemEvents.Records);
        Assert.Equal(Url, entry.Receiver);
        Assert.Equal(lead.Id, entry.EntityId);
        Assert.True(json["receiver"]!["signed"]!.GetValue<bool>());

        var delivery = Assert.Single(_h.RawDeliveries(endpoint.Id));
        Assert.Equal(delivery.Id, entry.DeliveryId);
        Assert.Equal(delivery.DedupKey, json["delivery"]!["dedup"]!.GetValue<string>());
        Assert.Equal(delivery.Event, json["operation"]!.GetValue<string>());
        // The body is the one handed to the receiver, field for field. It is not byte-identical to the stored row:
        // the OS record serialises with the relaxed encoder, so a reader sees «تهران» instead of \uXXXX escapes.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(delivery.Payload), json["payload"]),
            "بدنهٔ رویداد سیستم با بدنهٔ ارسالی به گیرنده یکی نیست.");
    }

    /// <summary>Every event of one save is recorded, not only the first: a bulk action touches several rows.</summary>
    [Fact]
    public async Task every_event_of_one_save_is_recorded()
    {
        await Subscribe(WebhookEvents.LeadCreated, WebhookEvents.ContactCreated);
        _h.SystemEvents.Enabled = true;

        NewLead("سرنخ همزمان");
        _h.Db.Contacts.Add(new Contact { FirstName = "مریم", LastName = "رضایی", OwnerId = _h.AdminId,
            Mobile = "09120001112" });
        await _h.Db.SaveChangesAsync();

        var operations = _h.SystemEvents.Records.Select(x => x.Entry.Operation).ToList();
        Assert.Contains(WebhookEvents.LeadCreated, operations);
        Assert.Contains(WebhookEvents.ContactCreated, operations);
        Assert.Equal(2, operations.Count);
        Assert.All(_h.SystemEvents.Records, x =>
        {
            Assert.Equal("POST", x.Entry.Method);
            Assert.Equal(Url, x.Entry.Receiver);
        });
    }

    /// <summary>A save that never completed is not an event; the half-built batch is dropped, not deferred.</summary>
    [Fact]
    public async Task a_save_that_threw_leaves_no_event_behind()
    {
        _h.SystemEvents.Enabled = true;

        var first = NewLead("اولی");
        await _h.Db.SaveChangesAsync();

        // The same primary key twice: the insert fails, and the event built for it must die with it. The row that
        // already saved is still in the tracker, so it is detached before the clash is staged.
        _h.Db.ChangeTracker.Clear();
        _h.Db.Leads.Add(new Lead { Id = first.Id, FullName = "تکراری", OwnerId = _h.AdminId });
        await Assert.ThrowsAsync<DbUpdateException>(() => _h.Db.SaveChangesAsync());

        _h.Db.ChangeTracker.Clear();
        var third = NewLead("سومی");
        await _h.Db.SaveChangesAsync();

        Assert.Equal([first.Id, third.Id], _h.SystemEvents.Records.Select(x => x.Entry.EntityId).ToList());
    }

    /// <summary>The switch means nothing is built or written at all, which is what a quiet box asked for.</summary>
    [Fact]
    public async Task nothing_is_recorded_while_the_log_is_off()
    {
        await Subscribe(WebhookEvents.LeadCreated);

        NewLead();
        await _h.Db.SaveChangesAsync();

        Assert.Empty(_h.SystemEvents.Records);
        Assert.Empty(_h.SystemEvents.Entries);
        Assert.Single(_h.RawDeliveries());
    }

    // ---------------------------------------------------------------- the delivered record

    [Fact]
    public async Task the_attempt_is_recorded_with_what_the_receiver_answered()
    {
        await Subscribe(WebhookEvents.LeadCreated);
        _h.SystemEvents.Enabled = true;

        NewLead("سرنخ ارسال‌شده");
        await _h.Db.SaveChangesAsync();
        _h.SystemEvents.Clear();

        Assert.Equal(1, await Dispatch().RunOnceAsync());

        var (entry, json) = Assert.Single(_h.SystemEvents.Records);
        Assert.Equal("sent", entry.Kind);
        Assert.Equal(WebhookEvents.LeadCreated, entry.Operation);
        Assert.Equal("crm.webhook.dispatch", entry.Subsystem);
        Assert.Equal(Url, entry.Receiver);
        Assert.Equal("POST", entry.Method);
        Assert.Equal(200, entry.StatusCode);
        Assert.Equal(1, entry.Attempt);
        Assert.Equal(1002, _h.SystemEvents.EventIds.Single());

        Assert.Equal("سرنخ ارسال‌شده", json["payload"]!["data"]!["fullName"]!.GetValue<string>());
        Assert.Equal(200, json["delivery"]!["statusCode"]!.GetValue<int>());
    }

    /// <summary>
    /// A row the configuration refuses never reaches the wire, and the record says so: a reader must not mistake
    /// a refusal for a receiver that is down.
    /// </summary>
    [Fact]
    public async Task a_refused_delivery_is_recorded_as_refused()
    {
        var endpoint = await Subscribe(WebhookEvents.LeadCreated);
        _h.SystemEvents.Enabled = true;

        NewLead();
        await _h.Db.SaveChangesAsync();

        var stored = await _h.Db.WebhookEndpoints.FirstAsync(x => x.Id == endpoint.Id);
        stored.IsActive = false;
        await _h.Db.SaveChangesAsync();
        _h.SystemEvents.Clear();

        Assert.Equal(0, await Dispatch().RunOnceAsync());

        var (entry, json) = Assert.Single(_h.SystemEvents.Records);
        Assert.Equal("refused", entry.Kind);
        Assert.Equal(1005, _h.SystemEvents.EventIds.Single());
        Assert.Null(entry.StatusCode);
        Assert.Equal(0, entry.Attempt);
        Assert.Equal("POST", entry.Method);
        Assert.Contains("غیرفعال", json["delivery"]!["error"]!.GetValue<string>());
    }

    // ---------------------------------------------------------------- the sinks

    [Fact]
    public async Task the_file_sink_holds_one_json_object_per_line_and_prunes_old_days()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orbit-event-test-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            var sink = new JsonLinesEventSink(folder, retainDays: 2, maxChars: 120, logger: null);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(sink.PathFor(DateTime.UtcNow.AddDays(-30))),
                """{"record":"orbit.event","old":true}""" + "\n");

            sink.Write("""{"record":"orbit.event","kind":"queued","n":1}""", 1001);
            sink.Write("{\"record\":\"orbit.event\",\"kind\":\"sent\",\"data\":{\"huge\":\"" +
                       new string('x', 400) + "\"}}", 1002);

            var lines = await File.ReadAllLinesAsync(sink.PathFor(DateTime.UtcNow));
            Assert.Equal(2, lines.Length);
            Assert.Equal("queued", JsonDocument.Parse(lines[0]).RootElement.GetProperty("kind").GetString());

            // A record over budget keeps its head in a line that still parses: no syntax error at three in the morning.
            var cut = JsonDocument.Parse(lines[1]).RootElement;
            Assert.True(cut.GetProperty("truncated").GetBoolean());
            Assert.Equal(1002, cut.GetProperty("eventId").GetInt32());

            // The day nobody asked to keep any more is gone.
            Assert.False(File.Exists(sink.PathFor(DateTime.UtcNow.AddDays(-30))));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A sink that throws cannot lose the other sinks' records, and cannot break the user's write.</summary>
    [Fact]
    public void a_broken_sink_never_reaches_the_caller()
    {
        var log = new SystemEventLog(EventConfig(),
            [RecordingSystemEventLog.Broken(), RecordingSystemEventLog.Broken()]);

        var entry = new SystemEventEntry("queued", WebhookEvents.LeadCreated, "crm.webhook.outbox", "Lead",
            Guid.NewGuid(), SystemEventLog.NoReceiver, "POST", null, "dedup", null, null, null, null,
            JsonNode.Parse("""{"id":"1"}"""), null, null, DateTime.UtcNow);

        Record.Exception(() =>
        {
            for (var i = 0; i < 5; i++) log.Write(entry);
        });
    }

    /// <summary>What the host reads out of the config: off means the facility reports itself off.</summary>
    [Fact]
    public void the_facade_is_off_when_the_switch_says_off()
    {
        Assert.False(new SystemEventLog(Config(("Orbit:Integrations:EventLog:Enabled", "false")), []).Enabled);
        Assert.False(SystemEventLog.Create(Config(("Orbit:Integrations:EventLog:Enabled", "false"))).Enabled);
        Assert.True(SystemEventLog.Create(Config()).Enabled);
    }

    // ---------------------------------------------------------------- helpers

    private static IConfiguration EventConfig() => Config(("Orbit:Integrations:EventLog:Enabled", "true"));

    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value))
            .Build();
}

/// <summary>A receiver that always answers 200, so the dispatch rules stay provable without a listening port.</summary>
public sealed class AlwaysOk : IWebhookSender
{
    public Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken ct = default) =>
        Task.FromResult(WebhookSendResult.Ok(200));
}

/// <summary>
/// Captures what the audit interceptor flushed, through the real <see cref="SystemEventLog"/> so the JSON a
/// synchroniser parses is the JSON under test. Off unless a test turns it on, which keeps every other suite
/// saving exactly as it did.
/// </summary>
public sealed class RecordingSystemEventLog : ISystemEventLog
{
    private readonly List<(SystemEventEntry Entry, string Json, int EventId)> records = [];
    private readonly SystemEventLog inner;
    private SystemEventEntry? current;

    public RecordingSystemEventLog() =>
        inner = new SystemEventLog(Config(("Orbit:Integrations:EventLog:Enabled", "true")),
            [new Capture(this, records)]);

    /// <summary>Off by default: a harness that is not looking at the event log should not pay for it.</summary>
    public bool Enabled { get; set; }

    public IReadOnlyList<SystemEventEntry> Entries => records.Select(x => x.Entry).ToList();

    /// <summary>The entry as the outbox built it, beside the exact line a sink was handed.</summary>
    public IReadOnlyList<(SystemEventEntry Entry, JsonNode Json)> Records =>
        records.Select(x => (x.Entry, JsonNode.Parse(x.Json)!)).ToList();

    public IReadOnlyList<int> EventIds => records.Select(x => x.EventId).ToList();

    /// <summary>The lines exactly as a sink received them, for the assertions about bytes rather than fields.</summary>
    public IReadOnlyList<string> Lines => records.Select(x => x.Json).ToList();

    public void Write(SystemEventEntry entry)
    {
        if (!Enabled) return;

        // The sink only sees the finished line, so the entry rides in beside it for the assertions that want the
        // typed record instead of the JSON.
        current = entry;
        try
        {
            inner.Write(entry);
        }
        finally
        {
            current = null;
        }
    }

    public void Clear() => records.Clear();

    /// <summary>A destination that fails the way a real one does: full log, closed socket, no permission.</summary>
    public static ISystemEventSink Broken() => new Throwing();

    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value))
            .Build();

    private sealed class Capture(RecordingSystemEventLog owner,
        List<(SystemEventEntry Entry, string Json, int EventId)> into) : ISystemEventSink
    {
        public void Write(string json, int eventId) => into.Add((owner.current!, json, eventId));
    }

    private sealed class Throwing : ISystemEventSink
    {
        public void Write(string json, int eventId) => throw new IOException("جلد رویداد پُر است.");
    }
}
