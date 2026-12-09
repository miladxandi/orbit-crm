using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// One thing that happened in Orbit, in the shape an outside synchroniser needs: the operation, where it was
/// sent, how it was sent, and the full body. Written to the operating system's own event record, not only to the
/// database, so a middleware on the same machine (WSL/agent/bus tool) reads the change without ever calling the
/// Orbit API.
/// </summary>
public sealed record SystemEventEntry(
    /// <summary>What stage produced the record: queued, sent, failed, dead or refused.</summary>
    string Kind,
    /// <summary>The business event, e.g. <c>lead.created</c> — the operation type a receiver branches on.</summary>
    string Operation,
    /// <summary>The part of Orbit the record belongs to, e.g. <c>crm.webhook.outbox</c>.</summary>
    string Subsystem,
    string EntityType,
    Guid EntityId,
    /// <summary>Where it goes: the endpoint URL, or <see cref="SystemEventLog.NoReceiver"/> when nothing is subscribed.</summary>
    string Receiver,
    /// <summary>The web method of the request the receiver is handed. The event bus only ever POSTs.</summary>
    string Method,
    Guid? DeliveryId,
    string? DedupKey,
    int? Attempt,
    int? StatusCode,
    string? Error,
    /// <summary>Field-level new values (or from/to for an update), so a reader never diffs two snapshots.</summary>
    JsonObject? Changed,
    /// <summary>The exact JSON handed to the receiver, as an object rather than an escaped string.</summary>
    JsonNode? Payload,
    Guid? ActorId,
    string? ActorName,
    DateTime OccurredAtUtc);

/// <summary>
/// The machine-readable twin of the event bus. Every event the outbox queues is written here too — including when
/// no endpoint is subscribed, which is the point: a synchroniser attached to the OS log does not need an Orbit
/// endpoint, an account, or a network call to know what changed.
/// </summary>
public interface ISystemEventLog
{
    /// <summary>False when the whole facility is switched off; callers may skip building the entry then.</summary>
    bool Enabled { get; }

    /// <summary>Writes one record. Cannot throw: an unwritable log is never allowed to fail the user's write.</summary>
    void Write(SystemEventEntry entry);
}

/// <summary>A destination for the records: Windows Event Log, the systemd journal, a JSONL file.</summary>
public interface ISystemEventSink
{
    /// <summary>Stable numeric id for the OS log (1001 queued, 1002 sent, 1003 failed, 1004 dead, 1005 refused).</summary>
    void Write(string json, int eventId);
}

/// <summary>
/// Shapes a <see cref="SystemEventEntry"/> into one JSON document and hands it to every sink the current
/// operating system offers. Composed once at startup from <c>Orbit:Integrations:EventLog:*</c>.
/// </summary>
public sealed class SystemEventLog : ISystemEventLog
{
    /// <summary>The record carries no endpoint when the workspace has none; a synchroniser still gets the event.</summary>
    public const string NoReceiver = "none";

    /// <summary>Schema tag so a reader can tell Orbit records apart from everything else in the same log.</summary>
    public const string RecordTag = "orbit.event";

    public const int SchemaVersion = 1;

    /// <summary>
    /// camelCase like the receiver-facing JSON, but with the relaxed encoder: an operator opening eventvwr.msc or
    /// tailing the file reads «تهران», not four \u escapes per word. The webhook body itself keeps its own
    /// serialisation — this only shapes the OS record around it.
    /// </summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Dictionary<string, int> EventIds = new(StringComparer.Ordinal)
    {
        ["queued"] = 1001,
        ["sent"] = 1002,
        ["failed"] = 1003,
        ["dead"] = 1004,
        ["refused"] = 1005
    };

    private readonly ISystemEventSink[] sinks;
    private readonly ILogger<SystemEventLog>? logger;
    private readonly JsonObject host;
    private int failures;

    public SystemEventLog(IConfiguration config, IEnumerable<ISystemEventSink> sinks,
        ILogger<SystemEventLog>? logger = null)
    {
        Enabled = config.GetValue("Orbit:Integrations:EventLog:Enabled", true);
        this.sinks = Enabled ? sinks.Where(x => x is not null).ToArray() : [];
        this.logger = logger;
        host = HostBlock();
    }

    public bool Enabled { get; }

    public void Write(SystemEventEntry entry)
    {
        if (!Enabled || sinks.Length == 0) return;

        try
        {
            var (json, eventId) = Record(entry, host, Json);

            foreach (var sink in sinks)
            {
                try
                {
                    sink.Write(json, eventId);
                }
                catch (Exception ex)
                {
                    // One dead sink (a full event log, a missing /dev/log) must not stop the others.
                    if (++failures <= 3) logger?.LogWarning(ex, "ثبت رویداد در سیستم‌عامل ناموفق بود.");
                }
            }
        }
        catch (Exception ex)
        {
            if (++failures <= 3) logger?.LogWarning(ex, "رویداد سیستم قابل ساخت نبود.");
        }
    }

    /// <summary>
    /// The document itself, split out so the tests assert the exact fields a synchroniser parses. <c>payload</c>
    /// is the body as an object: the reader gets the new values, not an escaped copy of a string.
    /// </summary>
    internal static (string Json, int EventId) Record(SystemEventEntry e, JsonObject host,
        JsonSerializerOptions options)
    {
        var root = new JsonObject
        {
            ["record"] = RecordTag,
            ["version"] = SchemaVersion,
            ["kind"] = e.Kind,
            ["operation"] = e.Operation,
            ["occurredAtUtc"] = e.OccurredAtUtc,
            ["entity"] = new JsonObject { ["type"] = e.EntityType, ["id"] = e.EntityId },
            ["receiver"] = new JsonObject
            {
                ["subsystem"] = e.Subsystem,
                ["url"] = e.Receiver,
                ["method"] = e.Method,
                ["signed"] = e.Receiver != NoReceiver
            },
            ["delivery"] = new JsonObject
            {
                ["id"] = e.DeliveryId,
                ["dedup"] = e.DedupKey,
                ["attempt"] = e.Attempt,
                ["statusCode"] = e.StatusCode,
                ["error"] = e.Error
            },
            ["actor"] = new JsonObject { ["id"] = e.ActorId, ["name"] = e.ActorName },
            ["host"] = (JsonObject)host.DeepClone(),
            ["payload"] = e.Payload
        };

        if (e.Changed is { Count: > 0 }) root["changed"] = e.Changed;

        return (root.ToJsonString(options), EventId(e.Kind));
    }

    public static int EventId(string kind) => EventIds.GetValueOrDefault(kind, 1000);

    /// <summary>
    /// Which process wrote the record. A machine with several Orbit instances (api + web) needs this to tell
    /// them apart, and a synchroniser needs it to ignore its own echo.
    /// </summary>
    private static JsonObject HostBlock()
    {
        var process = System.Diagnostics.Process.GetCurrentProcess();

        return new JsonObject
        {
            ["machine"] = Environment.MachineName,
            ["os"] = Environment.OSVersion.VersionString,
            ["platform"] = OperatingSystem.IsWindows() ? "windows"
                : OperatingSystem.IsLinux() ? "linux"
                : OperatingSystem.IsMacOS() ? "macos" : "other",
            ["app"] = process.ProcessName,
            ["pid"] = process.Id,
            ["startedAtUtc"] = process.StartTime.ToUniversalTime(),
            ["directory"] = AppContext.BaseDirectory,
            ["instanceId"] = Environment.MachineName + ":" + process.Id
        };
    }

    /// <summary>
    /// The sinks the running operating system offers, from one config block. The file sink is always included
    /// unless it is switched off: the OS logs rotate, drop, or refuse unprivileged writes, and a synchroniser
    /// needs one place that is guaranteed to hold the record.
    /// </summary>
    public static SystemEventLog Create(IConfiguration config, ILogger<SystemEventLog>? logger = null)
    {
        var enabled = config.GetValue("Orbit:Integrations:EventLog:Enabled", true);
        var sinks = new List<ISystemEventSink>();

        if (enabled)
        {
            var directory = config.GetValue<string>("Orbit:Integrations:EventLog:Directory");

            if (config.GetValue("Orbit:Integrations:EventLog:File", true))
                sinks.Add(new JsonLinesEventSink(directory,
                    config.GetValue("Orbit:Integrations:EventLog:RetainDays", 14),
                    config.GetValue("Orbit:Integrations:EventLog:MaxRecordChars", 30000), logger));

            if (OperatingSystem.IsWindows() && config.GetValue("Orbit:Integrations:EventLog:Windows", true))
                sinks.Add(new WindowsEventLogSink(
                    config.GetValue("Orbit:Integrations:EventLog:LogName", "Application"),
                    config.GetValue("Orbit:Integrations:EventLog:Source", "Orbit CRM"), logger));
            else if (config.GetValue("Orbit:Integrations:EventLog:Journal", true))
                sinks.Add(new JournalEventSink(config.GetValue("Orbit:Integrations:EventLog:JournalSocket", "/dev/log"),
                    config.GetValue("Orbit:Integrations:EventLog:Ident", "orbit-crm"), logger));
        }

        return new SystemEventLog(config, sinks, logger);
    }
}
