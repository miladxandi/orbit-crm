using System.Runtime.Versioning;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using System.Net.Sockets;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// The dependable half of the record: one JSON object per line in a rotating file. Windows Event Log and the
/// journal both rotate, both cap a message, and both can refuse an unprivileged writer, so the file is what a
/// synchroniser is pointed at when it must not miss anything.
/// </summary>
public sealed class JsonLinesEventSink : ISystemEventSink
{
    /// <summary>Filename prefix; a reader globs <c>orbit-events-*.jsonl</c> for a window of history.</summary>
    public const string Prefix = "orbit-events-";

    public const string Extension = ".jsonl";

    private readonly string directory;
    private readonly int retainDays;
    private readonly int maxChars;
    private readonly ILogger? logger;
    private readonly object gate = new();
    private DateOnly pruned;

    public JsonLinesEventSink(string? directory, int retainDays, int maxChars, ILogger? logger)
    {
        this.directory = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(AppContext.BaseDirectory, "logs")
            : directory;
        this.retainDays = retainDays <= 0 ? 14 : retainDays;
        this.maxChars = maxChars <= 0 ? 30000 : maxChars;
        this.logger = logger;
    }

    /// <summary>
    /// The file a day's records land in, named by UTC date so writers and readers never disagree. Invariant
    /// culture on purpose: this box runs under a Persian user profile, where a plain date format would name the
    /// file after the Solar Hijri year and the reader's own glob would never match it.
    /// </summary>
    public string PathFor(DateTime dayUtc) =>
        Path.Combine(directory,
            $"{Prefix}{dayUtc.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}{Extension}");

    /// <summary>The directory actually used, for the docs and for a reader that has to be told where to look.</summary>
    public string Folder => directory;

    public void Write(string json, int eventId)
    {
        var now = DateTime.UtcNow;
        var path = PathFor(now);

        lock (gate)
        {
            System.IO.Directory.CreateDirectory(directory);

            // Appended per write rather than held open: the record survives a crash in the same tick, and a
            // second Orbit process on the box can share the file without either losing lines.
            using (var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            {
                writer.WriteLine(Keep(json, eventId));
            }

            if (pruned != DateOnly.FromDateTime(now))
            {
                pruned = DateOnly.FromDateTime(now);
                Prune(now);
            }
        }
    }

    /// <summary>
    /// A record longer than the writer's budget keeps its head in a valid line instead of a half-written object:
    /// a reader that parses every line must never meet a syntax error at 03:00.
    /// </summary>
    private string Keep(string json, int eventId)
    {
        if (json.Length <= maxChars) return json;

        return new JsonObject
        {
            ["record"] = SystemEventLog.RecordTag,
            ["version"] = SystemEventLog.SchemaVersion,
            ["truncated"] = true,
            ["eventId"] = eventId,
            ["chars"] = json.Length,
            ["head"] = json[..maxChars]
        }.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    /// <summary>Removes days the operator did not ask to keep; a busy workspace would otherwise grow forever.</summary>
    private void Prune(DateTime now)
    {
        try
        {
            var cutoff = DateOnly.FromDateTime(now.AddDays(-retainDays));

            foreach (var file in System.IO.Directory.GetFiles(directory, Prefix + "*" + Extension))
            {
                var name = Path.GetFileNameWithoutExtension(file)[Prefix.Length..];
                if (DateOnly.TryParse(name, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var day) && day < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "پاک‌سازی رویدادهای قدیمی انجام نشد.");
        }
    }
}

/// <summary>
/// Windows Event Log: the record appears in eventvwr.msc and to <c>Get-WinEvent</c>/<c>wevtutil</c>, which is how
/// a Windows-side agent reads Orbit without an API call. Writing needs a registered source, and creating one needs
/// elevation: an API hosted as a service (LocalSystem) registers it on the first write, a plain unprivileged
/// <c>dotnet Orbit.Api.dll</c> cannot. When the log is not reachable the sink gives up quietly after one warning:
/// the file sink still has every record. See docs/DEPLOYMENT.md for the one-time <c>New-EventLog</c> command.
/// </summary>
public sealed class WindowsEventLogSink : ISystemEventSink
{
    private readonly string logName;
    private readonly string source;
    private readonly ILogger? logger;
    private readonly object gate = new();
    private EventLog? log;
    private bool refused;

    public WindowsEventLogSink(string logName, string source, ILogger? logger)
    {
        this.logName = logName;
        this.source = source;
        this.logger = logger;
    }

    public void Write(string json, int eventId)
    {
        if (refused) return;
        if (!OperatingSystem.IsWindows())
        {
            refused = true;
            return;
        }

        lock (gate)
        {
            try
            {
                log ??= Open();
                log!.WriteEntry(json, EventLogEntryType.Information, eventId);
            }
            catch (PlatformNotSupportedException)
            {
                // A non-Windows deployment should not reach this far, but must never fail because of it.
                refused = true;
            }
            catch (Exception ex)
            {
                refused = true;
                log = null;
                logger?.LogWarning(ex,
                    "رویدادها در Event Log ویندوز نوشته نمی‌شوند؛ فایل لاگ رویداد همچنان فعال است.");
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private EventLog Open()
    {
        if (!EventLog.SourceExists(source)) EventLog.CreateEventSource(source, logName);

        return new EventLog(logName, ".", source);
    }
}

/// <summary>
/// The systemd journal, through the syslog socket every Linux deployment already has. <c>journalctl -t orbit-crm
/// -o json</c> is the read path for a middleware on the server, so nothing on the Linux side needs an Orbit
/// credential. If the box has no <c>/dev/log</c> (a minimal container), the sink stops after one attempt and the
/// file sink carries the record instead.
/// </summary>
public sealed class JournalEventSink : ISystemEventSink
{
    private const int FacilityLocal0 = 16;
    private const int PriorityInfo = 6;

    private readonly string socketPath;
    private readonly string ident;
    private readonly ILogger? logger;
    private readonly object gate = new();
    private bool refused;

    public JournalEventSink(string socketPath, string ident, ILogger? logger)
    {
        this.socketPath = socketPath;
        this.ident = ident;
        this.logger = logger;
    }

    public void Write(string json, int eventId)
    {
        if (refused) return;

        lock (gate)
        {
            try
            {
                if (!File.Exists(socketPath))
                {
                    refused = true;
                    logger?.LogWarning("سوکت {Socket} رویداد وجود ندارد؛ رویدادها فقط در فایل لاگ نوشته می‌شوند.", socketPath);
                    return;
                }

                using var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
                var target = new UnixDomainSocketEndPoint(socketPath);

                // <priority>ident[pid]: {json} — journald parses the prefix and keeps the JSON in MESSAGE.
                var line = $"<{PriorityInfo + FacilityLocal0 * 8}>{ident}[{Environment.ProcessId}]: {json}";
                socket.SendTo(Encoding.UTF8.GetBytes(line), target);
            }
            catch (Exception ex)
            {
                refused = true;
                logger?.LogWarning(ex, "نوشتن در journal ناموفق بود؛ فایل لاگ رویداد همچنان فعال است.");
            }
        }
    }
}
