using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>CallService</c>. Outcome rules ("a connected call needs a note") are
/// enforced by the API; the client just surfaces the resulting <c>DomainRuleException</c>.
/// </summary>
public sealed class CallApiClient(OrbitHttpClient api) : ICallService
{
    private const string Root = "api/calls";

    public Task<PagedResult<CallListItemDto>> ListAsync(CallFilters filters, CancellationToken ct = default)
        => api.GetAsync<PagedResult<CallListItemDto>>(api.Url(Root, filters), ct);

    public Task<CallBucketCounts> CountsAsync(CancellationToken ct = default)
        => api.GetAsync<CallBucketCounts>($"{Root}/counts", ct);

    public Task<ActivityAgendaDto> AgendaAsync(DateOnly? dayUtc, CancellationToken ct = default)
        => api.GetAsync<ActivityAgendaDto>(api.UrlWith($"{Root}/agenda", ("day", dayUtc)), ct);

    public Task<CallDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<CallDto>($"{Root}/{id}", ct);

    public Task<CallDto> ScheduleAsync(ScheduleCallRequest request, CancellationToken ct = default)
        => api.PostAsync<CallDto>(Root, request, ct);

    public Task<CallDto> UpdateAsync(Guid id, UpdateCallRequest request, CancellationToken ct = default)
        => api.PutAsync<CallDto>($"{Root}/{id}", request, ct);

    public Task<CallDto> CompleteAsync(Guid id, CompleteCallRequest request, CancellationToken ct = default)
        => api.PostAsync<CallDto>($"{Root}/{id}/complete", request, ct);

    public Task<CallDto> CancelAsync(Guid id, CancelCallRequest request, CancellationToken ct = default)
        => api.PostAsync<CallDto>($"{Root}/{id}/cancel", request, ct);

    public Task<CallDto> MarkMissedAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<CallDto>($"{Root}/{id}/missed", null, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);
}
