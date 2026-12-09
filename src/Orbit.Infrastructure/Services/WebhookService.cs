using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Webhooks;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// The settings screen's view of the outbound queue. Creating an endpoint is configuration, not CRM data, so
/// every method needs settings.manage and every write invalidates the snapshot the save path reads.
/// </summary>
public sealed class WebhookService(OrbitDbContext db, ICurrentUser currentUser, IConfiguration config,
    WebhookDispatch dispatch, WebhookEndpointDirectory directory) : ServiceBase(db, currentUser), IWebhookService
{
    /// <summary>Persian captions for the allow-list, so the page lists what the server actually emits.</summary>
    private static readonly (string Name, string Caption, string Hint)[] Catalog =
    [
        (WebhookEvents.LeadCreated, "سرنخ ساخته شد", "هر سرنخ جدیدی که ثبت می‌شود."),
        (WebhookEvents.LeadQualified, "سرنخ واجد شرایط شد", "وقتی وضعیت سرنخ به «واجد شرایط» تغییر می‌کند."),
        (WebhookEvents.CustomerCreated, "مشتری ساخته شد", "هر مشتری جدید."),
        (WebhookEvents.ContactCreated, "مخاطب ساخته شد", "هر مخاطب جدید."),
        (WebhookEvents.DealStageMoved, "فروش به مرحلهٔ بعد رفت", "تغییر مرحله در خطوط فروش."),
        (WebhookEvents.DealWon, "فروش برده شد", "بسته شدن معامله با برنده."),
        (WebhookEvents.DealLost, "فروش باخته شد", "بسته شدن معامله با بازنده."),
        (WebhookEvents.CallCompleted, "تماس انجام شد", "ثبت نتیجه برای یک تماس."),
        (WebhookEvents.TaskCompleted, "کار انجام شد", "بستن یک کار باز.")
    ];

    public Task<IReadOnlyList<WebhookEventOptionDto>> CatalogAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        return Task.FromResult<IReadOnlyList<WebhookEventOptionDto>>(
            [.. Catalog.Select(x => new WebhookEventOptionDto(x.Name, x.Caption, x.Hint))]);
    }

    public async Task<IReadOnlyList<WebhookEndpointDto>> ListAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var rows = await Db.WebhookEndpoints.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var ids = rows.Select(x => x.Id).ToList();
        var stats = await Db.WebhookDeliveries.Where(x => ids.Contains(x.EndpointId))
            .GroupBy(x => x.EndpointId)
            .Select(g => new EndpointStats(g.Key,
                g.Count(x => x.Status == WebhookDeliveryStatus.Pending),
                g.Count(x => x.Status == WebhookDeliveryStatus.Failed),
                g.Count(x => x.Status == WebhookDeliveryStatus.Dead),
                g.Max(x => (DateTime?)x.CreatedAtUtc)))
            .ToListAsync(ct);

        var byId = stats.ToDictionary(x => x.EndpointId);
        return [.. rows.Select(x => MapCore(x, byId.TryGetValue(x.Id, out var c) ? c : null))];
    }

    public async Task<CreatedWebhookEndpointDto> CreateAsync(UpsertWebhookEndpointRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var url = NormalizeUrl(request.Url);
        var secret = WebhookSigner.NewSecret();
        var events = NormalizeEvents(request.Events);

        var row = new WebhookEndpoint
        {
            Url = url,
            Secret = secret,
            Description = Clip(request.Description, 300),
            IsActive = request.IsActive,
            EventsCsv = WebhookEvents.Join(events),
            CreatedById = ActorId,
            CreatedAtUtc = DateTime.UtcNow
        };

        Db.WebhookEndpoints.Add(row);
        await Db.SaveChangesAsync(ct);
        directory.Invalidate();

        return new CreatedWebhookEndpointDto(await MapAsync(row, ct), secret);
    }

    public async Task<WebhookEndpointDto> UpdateAsync(Guid id, UpsertWebhookEndpointRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var row = await FindAsync(id, ct, tracking: true);
        var url = NormalizeUrl(request.Url);
        var events = NormalizeEvents(request.Events);

        row.Url = url;
        row.Description = Clip(request.Description, 300);
        row.IsActive = request.IsActive;
        row.EventsCsv = WebhookEvents.Join(events);
        row.UpdatedAtUtc = DateTime.UtcNow;
        row.UpdatedById = ActorId;

        await Db.SaveChangesAsync(ct);
        directory.Invalidate();

        return await MapAsync(row, ct);
    }

    public async Task<CreatedWebhookEndpointDto> RotateSecretAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var row = await FindAsync(id, ct, tracking: true);
        var secret = WebhookSigner.NewSecret();

        row.Secret = secret;
        row.UpdatedAtUtc = DateTime.UtcNow;
        row.UpdatedById = ActorId;
        await Db.SaveChangesAsync(ct);
        directory.Invalidate();

        return new CreatedWebhookEndpointDto(await MapAsync(row, ct), secret);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var row = await FindAsync(id, ct, tracking: true);
        row.IsDeleted = true;
        row.DeletedAtUtc = DateTime.UtcNow;
        row.DeletedById = ActorId;
        await Db.SaveChangesAsync(ct);
        directory.Invalidate();
    }

    public async Task<WebhookDeliveryDto> TestAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var row = await FindAsync(id, ct, tracking: true);
        var delivery = await dispatch.TestAsync(row, ct);
        return Map(delivery);
    }

    public async Task<IReadOnlyList<WebhookDeliveryDto>> DeliveriesAsync(Guid id, int take = 50,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        await FindAsync(id, ct);

        var rows = await Db.WebhookDeliveries.AsNoTracking()
            .Where(x => x.EndpointId == id)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct);

        return [.. rows.Select(Map)];
    }

    public async Task<WebhookDeliveryDto> ResendAsync(Guid deliveryId, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var delivery = await Db.WebhookDeliveries.FirstOrDefaultAsync(x => x.Id == deliveryId, ct)
                       ?? throw new NotFoundException(nameof(WebhookDelivery), deliveryId);

        var endpoint = await Db.WebhookEndpoints.AsNoTracking().FirstOrDefaultAsync(x => x.Id == delivery.EndpointId, ct)
                       ?? throw new NotFoundException(nameof(WebhookEndpoint), delivery.EndpointId);

        await dispatch.ResendAsync(delivery, endpoint, ct);
        return Map(delivery);
    }

    private async Task<WebhookEndpoint> FindAsync(Guid id, CancellationToken ct, bool tracking = false)
    {
        var query = tracking ? Db.WebhookEndpoints : Db.WebhookEndpoints.AsNoTracking();
        return await query.FirstOrDefaultAsync(x => x.Id == id, ct)
               ?? throw new NotFoundException(nameof(WebhookEndpoint), id);
    }

    private string NormalizeUrl(string value)
    {
        var url = (value ?? string.Empty).Trim();
        if (url.Length == 0) throw new DomainRuleException("آدرس وب‌هوک الزامی است.");
        if (url.Length > 500) throw new DomainRuleException("آدرس وب‌هوک نباید بیشتر از ۵۰۰ نویسه باشد.");

        if (!WebhookGuard.IsAllowed(url, AllowInsecure, out var reason))
            throw new DomainRuleException(reason ?? "آدرس وب‌هوک مجاز نیست.");

        return url;
    }

    private static List<string> NormalizeEvents(IEnumerable<string>? requested)
    {
        var known = Catalog.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var picked = (requested ?? []).Where(known.Contains).Distinct().ToList();
        if (picked.Count == 0) throw new DomainRuleException("دست‌کم‌تر یک رویداد برای ارسال انتخاب کنید.");
        return picked;
    }

    private bool AllowInsecure => config.GetValue("Orbit:Integrations:Webhooks:AllowInsecure", false);

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        return text.Length <= max ? text : text[..max];
    }

    private sealed record EndpointStats(Guid EndpointId, int Pending, int Failed, int Dead, DateTime? Last);

    private static WebhookEndpointDto MapCore(WebhookEndpoint row, EndpointStats? stats) =>
        new(row.Id, row.Url, row.Description, row.IsActive, row.Events, SecretHint(row.Secret), row.CreatedAtUtc,
            row.UpdatedAtUtc, stats?.Last, stats?.Pending ?? 0, stats?.Failed ?? 0, stats?.Dead ?? 0);

    private static string SecretHint(string secret) => secret.Length <= 8 ? secret : secret[..4] + "…" + secret[^4..];

    private async Task<WebhookEndpointDto> MapAsync(WebhookEndpoint row, CancellationToken ct)
    {
        var stats = await Db.WebhookDeliveries.AsNoTracking().Where(x => x.EndpointId == row.Id)
            .Select(x => new { x.Status, x.CreatedAtUtc })
            .ToListAsync(ct);

        return MapCore(row, new EndpointStats(row.Id,
            stats.Count(x => x.Status == WebhookDeliveryStatus.Pending),
            stats.Count(x => x.Status == WebhookDeliveryStatus.Failed),
            stats.Count(x => x.Status == WebhookDeliveryStatus.Dead),
            stats.Count == 0 ? null : stats.Max(x => (DateTime?)x.CreatedAtUtc)));
    }

    private static WebhookDeliveryDto Map(WebhookDelivery row) =>
        new(row.Id, row.Event, row.Status, row.Attempts, row.ResponseCode, row.LastError, row.CreatedAtUtc,
            row.NextAttemptAtUtc, row.SentAtUtc, row.DedupKey, row.Payload);
}
