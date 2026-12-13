using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>RelationshipService</c>. A relationship is the only place a person and
/// a company meet, so the client never tries to compose it from the two record clients.
/// </summary>
public sealed class RelationshipApiClient(OrbitHttpClient api) : IRelationshipService
{
    private const string Root = "api/relationships";

    public Task<RelationshipDto> CreateAsync(UpsertRelationshipRequest request, CancellationToken ct = default)
        => api.PostAsync<RelationshipDto>(Root, request, ct);

    public Task<RelationshipDto> UpdateAsync(Guid id, UpsertRelationshipRequest request,
        CancellationToken ct = default)
        => api.PutAsync<RelationshipDto>($"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    public Task<IReadOnlyList<RelationshipDto>> ForAccountAsync(Guid accountId, CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<RelationshipDto>>($"{Root}/by-account/{accountId}", ct);

    public Task<IReadOnlyList<RelationshipDto>> ForContactAsync(Guid contactId, CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<RelationshipDto>>($"{Root}/by-contact/{contactId}", ct);

    public Task<RelationshipNetworkDto> AccountNetworkAsync(Guid accountId, CancellationToken ct = default)
        => api.GetAsync<RelationshipNetworkDto>($"{Root}/map/account/{accountId}", ct);

    public Task<RelationshipNetworkDto> ContactNetworkAsync(Guid contactId, CancellationToken ct = default)
        => api.GetAsync<RelationshipNetworkDto>($"{Root}/map/contact/{contactId}", ct);
}
