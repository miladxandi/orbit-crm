using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>OpportunityService</c>. Stage moves, probability and forecast maths are
/// server rules; the client only reports intent and renders the answer.
/// </summary>
public sealed class OpportunityApiClient(OrbitHttpClient api) : IOpportunityService
{
    private const string Root = "api/opportunities";

    public Task<PagedResult<OpportunityListItemDto>> ListAsync(OpportunityFilters filters,
        CancellationToken ct = default)
        => api.GetAsync<PagedResult<OpportunityListItemDto>>(api.Url(Root, filters), ct);

    public Task<OpportunityTabCounts> CountsAsync(OpportunityFilters filters, CancellationToken ct = default)
        => api.GetAsync<OpportunityTabCounts>(api.Url($"{Root}/counts", filters), ct);

    public Task<PipelineBoardDto> BoardAsync(OpportunityFilters filters, CancellationToken ct = default)
        => api.GetAsync<PipelineBoardDto>(api.Url($"{Root}/board", filters), ct);

    public Task<OpportunityDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<OpportunityDto>($"{Root}/{id}", ct);

    public Task<OpportunityDto> CreateAsync(CreateOpportunityRequest request, CancellationToken ct = default)
        => api.PostAsync<OpportunityDto>(Root, request, ct);

    public Task<OpportunityDto> UpdateAsync(Guid id, UpdateOpportunityRequest request,
        CancellationToken ct = default)
        => api.PutAsync<OpportunityDto>($"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    public Task<OpportunityDto> MoveStageAsync(Guid id, MoveStageRequest request, CancellationToken ct = default)
        => api.PostAsync<OpportunityDto>($"{Root}/{id}/stage", request, ct);

    public Task<OpportunityDto> UpdateNextStepAsync(Guid id, UpdateNextStepRequest request,
        CancellationToken ct = default)
        => api.PostAsync<OpportunityDto>($"{Root}/{id}/next-step", request, ct);

    public Task<OpportunityDto> SetCommitteeAsync(Guid id, UpdateCommitteeRequest request,
        CancellationToken ct = default)
        => api.PostAsync<OpportunityDto>($"{Root}/{id}/committee", request, ct);

    public Task<ConvertOpportunityResult> ConvertToCustomerAsync(Guid id, ConvertOpportunityRequest request,
        CancellationToken ct = default)
        => api.PostAsync<ConvertOpportunityResult>($"{Root}/{id}/convert", request, ct);
}
