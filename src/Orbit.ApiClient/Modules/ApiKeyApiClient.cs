using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <see cref="IApiKeyService"/>. The IP that created a key is stamped by the API
/// itself, so the client passes nothing for it.
/// </summary>
public sealed class ApiKeyApiClient(OrbitHttpClient api) : IApiKeyService
{
    private const string Route = "api/settings/api-keys";

    public Task<IReadOnlyList<ApiKeyDto>> ListAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<ApiKeyDto>>(Route, ct);

    public Task<CreatedApiKeyDto> CreateAsync(CreateApiKeyRequest request, string? ipAddress,
        CancellationToken ct = default)
        => api.PostAsync<CreatedApiKeyDto>(Route, request, ct);

    public Task RevokeAsync(Guid id, CancellationToken ct = default) => api.DeleteAsync($"{Route}/{id}", ct);
}
