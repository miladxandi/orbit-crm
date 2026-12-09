using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>LeadService</c>. Page code injects <see cref="ILeadService"/> and never
/// learns whether the rules ran in the API process or here, which is what lets one Razor library serve
/// both Blazor hosts.
/// </summary>
public sealed class LeadApiClient(OrbitHttpClient api) : ILeadService
{
    private const string Root = "api/leads";

    public Task<PagedResult<LeadListItemDto>> ListAsync(LeadFilters filters, CancellationToken ct = default)
        => api.GetAsync<PagedResult<LeadListItemDto>>(api.Url(Root, filters), ct);

    public Task<LeadTabCounts> CountsAsync(LeadFilters filters, CancellationToken ct = default)
        => api.GetAsync<LeadTabCounts>(api.Url($"{Root}/counts", filters), ct);

    public Task<LeadDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<LeadDto>($"{Root}/{id}", ct);

    public Task<LeadDto> CreateAsync(CreateLeadRequest request, CancellationToken ct = default)
        => api.PostAsync<LeadDto>(Root, request, ct);

    public Task<LeadDto> UpdateAsync(Guid id, UpdateLeadRequest request, CancellationToken ct = default)
        => api.PutAsync<LeadDto>($"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    public Task<LeadDto> AssignAsync(Guid id, Guid ownerId, CancellationToken ct = default)
        => api.PostAsync<LeadDto>($"{Root}/{id}/assign", new { OwnerId = ownerId }, ct);

    public Task<LeadDto> SetStatusAsync(Guid id, LeadStatus status, CancellationToken ct = default)
        => api.PostAsync<LeadDto>($"{Root}/{id}/status", new { Status = status }, ct);

    public Task<LeadDto> SetFollowUpAsync(Guid id, DateTime? followUpAtUtc, CancellationToken ct = default)
        => api.PostAsync<LeadDto>($"{Root}/{id}/follow-up", new { FollowUpAtUtc = followUpAtUtc }, ct);

    public Task<ConvertLeadResult> ConvertAsync(Guid id, ConvertLeadRequest request, CancellationToken ct = default)
        => api.PostAsync<ConvertLeadResult>($"{Root}/{id}/convert", request, ct);
}
