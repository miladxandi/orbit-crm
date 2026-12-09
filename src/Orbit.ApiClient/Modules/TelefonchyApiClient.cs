using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>TelefonchyService</c>. The token never reaches this side: the API keeps
/// it and answers with only whether one is set. Audio routes return the stream the server opened from disk.
/// </summary>
public sealed class TelefonchyApiClient(OrbitHttpClient api) : ITelefonchyService
{
    private const string Root = "api/integrations/telefonchy";

    public Task<TelefonchyStatusDto> GetStatusAsync(CancellationToken ct = default)
        => api.GetAsync<TelefonchyStatusDto>($"{Root}/status", ct);

    public Task<TelefonchyStatusDto> UpdateAsync(UpdateTelefonchySettingsRequest request,
        CancellationToken ct = default)
        => api.PutAsync<TelefonchyStatusDto>($"{Root}/settings", request, ct);

    public Task<TelefonchyConnectionTestDto> TestConnectionAsync(CancellationToken ct = default)
        => api.PostAsync<TelefonchyConnectionTestDto>($"{Root}/test", null, ct);

    public Task<TelefonchyOverviewDto> OverviewAsync(CancellationToken ct = default)
        => api.GetAsync<TelefonchyOverviewDto>($"{Root}/overview", ct);

    public Task<PagedResult<TelefonchyCallDto>> ListCallsAsync(TelefonchyCallFilters filters,
        CancellationToken ct = default)
        => api.GetAsync<PagedResult<TelefonchyCallDto>>(api.Url($"{Root}/calls", filters), ct);

    public Task<TelefonchyCallDetailDto> GetCallAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<TelefonchyCallDetailDto>($"{Root}/calls/{id}", ct);

    public Task<TelefonchyCallDetailDto> LinkAsync(Guid id, LinkTelefonchyCallRequest request,
        CancellationToken ct = default)
        => api.PutAsync<TelefonchyCallDetailDto>($"{Root}/calls/{id}/link", request, ct);

    public async Task<(string FileName, string ContentType, Stream Content)> OpenRecordingAsync(Guid id,
        CancellationToken ct = default)
    {
        var file = await api.OpenStreamAsync($"{Root}/calls/{id}/recording", ct);
        return (file.FileName ?? $"{id:N}.mp3", file.ContentType ?? "audio/mpeg", file.Content);
    }

    public Task<TelefonchyCallDetailDto> FetchRecordingAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<TelefonchyCallDetailDto>($"{Root}/calls/{id}/recording", null, ct);

    public Task<TelefonchyCallDetailDto> RequestAnalysisAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<TelefonchyCallDetailDto>($"{Root}/calls/{id}/analysis/request", null, ct);

    public Task<TelefonchyCallDetailDto> RefreshAnalysisAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<TelefonchyCallDetailDto>($"{Root}/calls/{id}/analysis/refresh", null, ct);

    public Task<TelefonchySyncResultDto> SyncCallsAsync(CancellationToken ct = default)
        => api.PostAsync<TelefonchySyncResultDto>($"{Root}/sync/calls", null, ct);

    public Task<TelefonchySyncResultDto> SyncDirectoryAsync(CancellationToken ct = default)
        => api.PostAsync<TelefonchySyncResultDto>($"{Root}/sync/directory", null, ct);

    public Task<PagedResult<TelefonchyEventDto>> ListEventsAsync(TelefonchyEventFilters filters,
        CancellationToken ct = default)
        => api.GetAsync<PagedResult<TelefonchyEventDto>>(api.Url($"{Root}/events", filters), ct);

    public Task<IReadOnlyList<TelefonchyVoicemailDto>> ListVoicemailsAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<TelefonchyVoicemailDto>>($"{Root}/voicemails", ct);

    public Task<TelefonchyVoicemailDto> FetchVoicemailAsync(string fileId, CancellationToken ct = default)
        => api.PostAsync<TelefonchyVoicemailDto>(
            $"{Root}/voicemails/{Uri.EscapeDataString(fileId)}/fetch", null, ct);

    public Task<TelefonchyVoicemailDto> MarkVoicemailHeardAsync(Guid id, CancellationToken ct = default)
        => api.PutAsync<TelefonchyVoicemailDto>($"{Root}/voicemails/{id}/heard", null, ct);

    public async Task<(TelefonchyVoicemailDto Meta, Stream Content)> OpenVoicemailAsync(Guid id,
        CancellationToken ct = default)
    {
        var file = await api.OpenStreamAsync($"{Root}/voicemails/{id}/content", ct);

        // The list route already carries the metadata; the download headers only describe the bytes.
        var known = await ListVoicemailsAsync(ct);
        var meta = known.FirstOrDefault(v => v.Id == id)
                   ?? new TelefonchyVoicemailDto(id, id.ToString("N"), null, file.SizeBytes ?? 0L,
                       file.ContentType ?? "audio/mpeg", default, false, null, null,
                       $"{Root}/voicemails/{id}/content");

        return (meta, file.Content);
    }

    public Task<TelefonchySmartCallDto> ClickToCallAsync(TelefonchyClickToCallRequest request,
        CancellationToken ct = default)
        => api.PostAsync<TelefonchySmartCallDto>($"{Root}/click-to-call", request, ct);

    public Task<TelefonchySmartCallDto> RefreshSmartCallAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<TelefonchySmartCallDto>($"{Root}/smart-calls/{id}/refresh", null, ct);

    public Task<IReadOnlyList<TelefonchySmartCallDto>> RecentSmartCallsAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<TelefonchySmartCallDto>>($"{Root}/smart-calls", ct);

    public Task<IReadOnlyList<TelefonchyProvinceDto>> CitiesAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<TelefonchyProvinceDto>>($"{Root}/cities", ct);

    public Task<TelefonchyServerTimeDto> ServerTimeAsync(CancellationToken ct = default)
        => api.GetAsync<TelefonchyServerTimeDto>($"{Root}/server-time", ct);

    public Task AssignExtensionAsync(string number, Guid? userId, CancellationToken ct = default)
        => api.PutAsync($"{Root}/extensions/{Uri.EscapeDataString(number)}/assign",
            new { userId }, ct);
}
