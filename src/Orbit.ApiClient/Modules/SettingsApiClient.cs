using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>SettingsService</c>: workspace preferences, pipeline stages, lead sources
/// and the currency table. Nothing is cached here except the money rates, which live in
/// <c>ClientMoneyConverter</c> because the UI needs them during render.
/// </summary>
public sealed class SettingsApiClient(OrbitHttpClient api) : ISettingsService
{
    private const string Root = "api/settings";

    public Task<WorkspaceSettingsDto> GetWorkspaceAsync(CancellationToken ct = default)
        => api.GetAsync<WorkspaceSettingsDto>($"{Root}/workspace", ct);

    public Task<WorkspaceSettingsDto> UpdateWorkspaceAsync(UpdateWorkspaceSettingsRequest request,
        CancellationToken ct = default)
        => api.PutAsync<WorkspaceSettingsDto>($"{Root}/workspace", request, ct);

    public Task<MoneyContextDto> GetMoneyContextAsync(CancellationToken ct = default)
        => api.GetAsync<MoneyContextDto>($"{Root}/money", ct);

    public Task<FxRefreshResultDto> RefreshRatesAsync(CancellationToken ct = default)
        => api.PostAsync<FxRefreshResultDto>($"{Root}/money/refresh", null, ct);

    public Task<MoneyContextDto> UpdateRatesAsync(UpdateRatesRequest request, CancellationToken ct = default)
        => api.PutAsync<MoneyContextDto>($"{Root}/money", request, ct);

    public Task<IReadOnlyList<PipelineStageDto>> ListStagesAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<PipelineStageDto>>($"{Root}/stages", ct);

    public Task<PipelineStageDto> CreateStageAsync(UpsertPipelineStageRequest request,
        CancellationToken ct = default)
        => api.PostAsync<PipelineStageDto>($"{Root}/stages", request, ct);

    public Task<PipelineStageDto> UpdateStageAsync(Guid id, UpsertPipelineStageRequest request,
        CancellationToken ct = default)
        => api.PutAsync<PipelineStageDto>($"{Root}/stages/{id}", request, ct);

    public Task DeleteStageAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/stages/{id}", ct);

    public Task ReorderStagesAsync(IReadOnlyList<Guid> stageIdsInOrder, CancellationToken ct = default)
        => api.PostAsync($"{Root}/stages/reorder", new { StageIdsInOrder = stageIdsInOrder }, ct);

    public Task<IReadOnlyList<LeadSourceDto>> ListSourcesAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<LeadSourceDto>>($"{Root}/sources", ct);

    public Task<LeadSourceDto> CreateSourceAsync(UpsertLeadSourceRequest request, CancellationToken ct = default)
        => api.PostAsync<LeadSourceDto>($"{Root}/sources", request, ct);

    public Task<LeadSourceDto> UpdateSourceAsync(Guid id, UpsertLeadSourceRequest request,
        CancellationToken ct = default)
        => api.PutAsync<LeadSourceDto>($"{Root}/sources/{id}", request, ct);

    public Task DeleteSourceAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/sources/{id}", ct);

    public Task<IReadOnlyList<CurrencyDto>> ListCurrenciesAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<CurrencyDto>>($"{Root}/currencies", ct);

    public Task<CurrencyDto> UpsertCurrencyAsync(UpsertCurrencyRequest request, CancellationToken ct = default)
        => api.PostAsync<CurrencyDto>($"{Root}/currencies", request, ct);

    public Task DeleteCurrencyAsync(string code, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/currencies/{Uri.EscapeDataString(code)}", ct);
}
