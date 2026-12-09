using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>DashboardService</c>. The range is optional: without it the API uses
/// the workspace's own "this month" definition.
/// </summary>
public sealed class DashboardApiClient(OrbitHttpClient api) : IDashboardService
{
    public Task<DashboardDto> GetAsync(DateRange? range, CancellationToken ct = default)
        => api.GetAsync<DashboardDto>(
            api.UrlWith("api/dashboard", ("from", range?.FromUtc), ("to", range?.ToUtc)), ct);
}
