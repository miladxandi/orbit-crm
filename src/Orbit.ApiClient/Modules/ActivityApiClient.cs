using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>ActivityService</c>. The feed, a single record's timeline and manual
/// entries all come from the same table, so the client keeps them together.
/// </summary>
public sealed class ActivityApiClient(OrbitHttpClient api) : IActivityService
{
    private const string Root = "api/activities";

    public Task<ActivityFeedDto> FeedAsync(ActivityFilters filters, CancellationToken ct = default)
        => api.GetAsync<ActivityFeedDto>(api.Url($"{Root}/feed", filters), ct);

    public Task<IReadOnlyList<ActivityDto>> TimelineAsync(string entityKind, Guid id, int take = 50,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<ActivityDto>>(
            api.UrlWith($"{Root}/timeline/{Uri.EscapeDataString(entityKind)}/{id}", ("take", take)), ct);

    public Task<ActivityDto> AddAsync(CreateActivityRequest request, CancellationToken ct = default)
        => api.PostAsync<ActivityDto>(Root, request, ct);
}
