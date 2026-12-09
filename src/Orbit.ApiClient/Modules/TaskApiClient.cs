using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>HTTP twin of the server-side <c>TaskService</c>.</summary>
public sealed class TaskApiClient(OrbitHttpClient api) : ITaskService
{
    private const string Root = "api/tasks";

    public Task<PagedResult<TaskDto>> ListAsync(TaskFilters filters, CancellationToken ct = default)
        => api.GetAsync<PagedResult<TaskDto>>(api.Url(Root, filters), ct);

    public Task<TaskDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<TaskDto>($"{Root}/{id}", ct);

    public Task<TaskDto> CreateAsync(CreateTaskRequest request, CancellationToken ct = default)
        => api.PostAsync<TaskDto>(Root, request, ct);

    public Task<TaskDto> UpdateAsync(Guid id, UpdateTaskRequest request, CancellationToken ct = default)
        => api.PutAsync<TaskDto>($"{Root}/{id}", request, ct);

    public Task<TaskDto> CompleteAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<TaskDto>($"{Root}/{id}/complete", null, ct);

    public Task<TaskDto> ReopenAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<TaskDto>($"{Root}/{id}/reopen", null, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);
}
