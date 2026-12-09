using Microsoft.Extensions.Caching.Memory;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// The active endpoints as one short snapshot, so a CRM write costs no query per event. Settings edits
/// invalidate it, and the loader deliberately runs on its own database scope: the snapshot is read from inside
/// an in-flight SaveChanges, and a second statement on that connection would collide with the retrying
/// execution strategy the host configures.
/// </summary>
public sealed class WebhookEndpointDirectory(IMemoryCache cache,
    Func<CancellationToken, Task<IReadOnlyList<WebhookEndpoint>>> load)
{
    private const string CacheKey = "orbit:webhooks:active";

    /// <summary>
    /// Bounds how long a URL revoked from another instance can keep receiving events; the instance that made the
    /// change drops the entry immediately.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    public async Task<IReadOnlyList<WebhookEndpoint>> ActiveAsync(CancellationToken ct = default) =>
        await cache.GetOrCreateAsync(CacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Window;
            return await load(ct);
        }) ?? [];

    /// <summary>For the synchronous SaveChanges path, which the services do not use but the interceptor answers.</summary>
    public IReadOnlyList<WebhookEndpoint> Active() =>
        cache.TryGetValue(CacheKey, out IReadOnlyList<WebhookEndpoint>? hit) && hit is not null
            ? hit
            : cache.GetOrCreate(CacheKey, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = Window;
                return load(CancellationToken.None).GetAwaiter().GetResult();
            }) ?? [];

    public void Invalidate() => cache.Remove(CacheKey);
}
