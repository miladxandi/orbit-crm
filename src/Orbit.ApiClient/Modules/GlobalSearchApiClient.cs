using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>HTTP twin of the server-side <c>GlobalSearchService</c>, used by the top bar.</summary>
public sealed class GlobalSearchApiClient(OrbitHttpClient api) : IGlobalSearchService
{
    public Task<GlobalSearchDto> SearchAsync(string query, int take = 5, CancellationToken ct = default)
        => api.GetAsync<GlobalSearchDto>(api.UrlWith("api/search", ("q", query), ("take", take)), ct);
}
