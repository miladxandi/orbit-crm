using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// Drains the outbox: it takes the rows that are due, POSTs each one exactly as it was queued, and records what
/// came back. Rows are written by <see cref="WebhookOutbox"/> inside the user's own transaction, so by the time
/// this runs the CRM change is already committed and a delivery can be retried for hours without touching it.
/// </summary>
public sealed class WebhookDispatch(OrbitDbContext db, IWebhookSender sender, IConfiguration config,
    ILogger<WebhookDispatch> logger, ISystemEventLog? systemLog = null)
{
    /// <summary>Small on purpose: one pass must finish well inside the worker tick, even with a slow receiver.</summary>
    public const int BatchSize = 25;

    public const int MaxAttempts = 5;

    /// <summary>1m, 5m, 30m, 2h; a receiver that is still refusing after that has a dead row to explain it.</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];

    public bool Enabled => config.GetValue("Orbit:Integrations:Webhooks:Enabled", true);

    private bool AllowInsecure => config.GetValue("Orbit:Integrations:Webhooks:AllowInsecure", false);

    /// <summary>Returns how many receivers took a delivery this pass.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        if (!Enabled) return 0;

        var now = DateTime.UtcNow;
        var rows = await db.WebhookDeliveries
            .Where(x => (x.Status == WebhookDeliveryStatus.Pending || x.Status == WebhookDeliveryStatus.Failed)
                        && x.NextAttemptAtUtc <= now)
            .OrderBy(x => x.NextAttemptAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (rows.Count == 0) return 0;

        var endpointIds = rows.Select(x => x.EndpointId).Distinct().ToList();
        var endpoints = (await db.WebhookEndpoints.AsNoTracking()
                .Where(x => endpointIds.Contains(x.Id)).ToListAsync(ct))
            .ToDictionary(x => x.Id);

        var delivered = 0;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            endpoints.TryGetValue(row.EndpointId, out var endpoint);
            if (await AttemptAsync(row, endpoint, DateTime.UtcNow, ct)) delivered++;
        }

        // One save for the batch: a worker restart mid-pass replays attempts, which the dedup header absorbs.
        await db.SaveChangesAsync(ct);
        if (delivered > 0) logger.LogInformation("وب‌هوک: {Count} رویداد ارسال شد.", delivered);

        return delivered;
    }

    /// <summary>
    /// One attempt against one row, mutating it for the caller to persist. Kept separate from
    /// <see cref="RunOnceAsync"/> so the «تست ارسال» button reports a live result instead of waiting a tick.
    /// </summary>
    public async Task<bool> AttemptAsync(WebhookDelivery row, WebhookEndpoint? endpoint, DateTime now,
        CancellationToken ct = default)
    {
        if (endpoint is null) return Refused(row, null, "آدرس وب‌هوک این رویداد حذف شده است.", now);
        if (!endpoint.IsActive) return Refused(row, endpoint, "این آدرس وب‌هوک غیرفعال است.", now);
        if (!WebhookGuard.Subscribed(endpoint, row.Event))
            return Refused(row, endpoint, "این رویداد از فهرست اشتراک این آدرس برداشته شده است.", now);
        if (!WebhookGuard.IsAllowed(endpoint.Url, AllowInsecure, out var urlReason))
            return Refused(row, endpoint, urlReason ?? "آدرس وب‌هوک مجاز نیست.", now);

        // Attempts counts POSTs the receiver actually got, so a row refused by a configuration check stays at 0
        // and the delivery log never reads like a receiver turned a real delivery down.
        row.Attempts++;

        var result = await sender.SendAsync(new WebhookRequest(row.Id, endpoint.Url, row.Payload, row.Event,
            row.DedupKey, endpoint.Secret), ct);

        row.ResponseCode = result.StatusCode;

        if (result.Delivered)
        {
            row.Status = WebhookDeliveryStatus.Sent;
            row.SentAtUtc = DateTime.UtcNow;
            row.LastError = null;
            Log("sent", row, endpoint, result.StatusCode, row.Attempts, null);
            return true;
        }

        row.LastError = Clip(result.Error ?? "ارسال نشد.");
        var exhausted = row.Attempts >= MaxAttempts;
        row.Status = exhausted ? WebhookDeliveryStatus.Dead : WebhookDeliveryStatus.Failed;
        row.NextAttemptAtUtc = exhausted ? now : DateTime.UtcNow + Backoff[Math.Min(row.Attempts - 1, Backoff.Count - 1)];
        Log(exhausted ? "dead" : "failed", row, endpoint, result.StatusCode, row.Attempts, row.LastError);
        return false;
    }

    /// <summary>
    /// Queues and immediately sends a ping for one endpoint. Persisted before the send so the delivery log shows
    /// the attempt even when the receiver hangs the connection.
    /// </summary>
    public async Task<WebhookDelivery> TestAsync(WebhookEndpoint endpoint, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new
        {
            id,
            @event = WebhookEvents.Ping,
            occurredAtUtc = now,
            data = new
            {
                endpointId = endpoint.Id,
                message = "آزمون اتصال از Orbit. این بدنه با کلید همین آدرس امضا شده است.",
                events = endpoint.Events
            }
        }, WebhookOutbox.Json);

        var row = new WebhookDelivery
        {
            Id = id,
            EndpointId = endpoint.Id,
            Event = WebhookEvents.Ping,
            Payload = payload,
            DedupKey = $"{WebhookEvents.Ping}:{endpoint.Id}:{id:N}",
            Status = WebhookDeliveryStatus.Pending,
            NextAttemptAtUtc = now,
            CreatedAtUtc = now
        };

        db.WebhookDeliveries.Add(row);
        await db.SaveChangesAsync(ct);

        await AttemptAsync(row, endpoint, DateTime.UtcNow, ct);
        await db.SaveChangesAsync(ct);

        return row;
    }

    /// <summary>
    /// Replays a stored body verbatim — same bytes, same signature — so a receiver that was briefly down sees the
    /// event exactly as it was first written.
    /// </summary>
    public async Task<bool> ResendAsync(WebhookDelivery row, WebhookEndpoint endpoint, CancellationToken ct = default)
    {
        row.Attempts = 0;
        row.Status = WebhookDeliveryStatus.Pending;
        row.NextAttemptAtUtc = DateTime.UtcNow;
        row.LastError = null;

        var ok = await AttemptAsync(row, endpoint, DateTime.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        return ok;
    }

    /// <summary>A configuration problem will not fix itself between retries, so the row stops here.</summary>
    private bool Refused(WebhookDelivery row, WebhookEndpoint? endpoint, string reason, DateTime now)
    {
        Refuse(row, reason, now);
        Log("refused", row, endpoint, null, row.Attempts, reason);
        return false;
    }

    private static bool Refuse(WebhookDelivery row, string reason, DateTime now)
    {
        row.Status = WebhookDeliveryStatus.Dead;
        row.LastError = reason;
        row.NextAttemptAtUtc = now;
        return false;
    }

    /// <summary>
    /// The delivered half of the OS record: the same body the receiver was handed, plus how it answered. That is
    /// what lets a synchroniser on this machine trust a line in the event log instead of asking Orbit.
    /// </summary>
    private void Log(string kind, WebhookDelivery row, WebhookEndpoint? endpoint, int? statusCode, int? attempt,
        string? error)
    {
        if (systemLog is not { Enabled: true }) return;

        JsonNode? payload = null;
        var entityType = string.Empty;
        var entityText = string.Empty;
        Guid? actorId = null;
        string? actorName = null;

        try
        {
            payload = JsonNode.Parse(row.Payload);
            entityType = payload?["entityType"]?.GetValue<string>() ?? string.Empty;
            entityText = payload?["entityId"]?.GetValue<string>() ?? string.Empty;
            actorId = payload?["actor"]?["id"]?.GetValue<Guid>();
            actorName = payload?["actor"]?["name"]?.GetValue<string>();
        }
        catch (Exception ex)
        {
            // A body that will not read is still worth a line: the queue id and the error are the useful part.
            logger.LogDebug(ex, "بدنه رویداد وب‌هوک برای لاگ سیستم خوانده نشد.");
        }

        systemLog.Write(new SystemEventEntry(kind, row.Event, "crm.webhook.dispatch",
            entityType.Length > 0 ? entityType : "WebhookDelivery",
            Guid.TryParse(entityText, out var id) ? id : row.Id,
            endpoint?.Url ?? SystemEventLog.NoReceiver, "POST", row.Id, row.DedupKey, attempt, statusCode, error,
            null, payload, actorId, actorName, DateTime.UtcNow));
    }

    private static string Clip(string? value, int max = 500) =>
        string.IsNullOrEmpty(value) ? "ارسال نشد." : (value.Length <= max ? value : value[..max]);

    /// <summary>Exposed for the docs and the tests: the exact bytes a signature is taken over.</summary>
    public static string SignatureOf(WebhookEndpoint endpoint, WebhookDelivery row) =>
        WebhookSigner.Compute(endpoint.Secret, Encoding.UTF8.GetBytes(row.Payload));
}
