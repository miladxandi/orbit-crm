using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <see cref="IMessagingService"/>, so a composer on a shared Razor page does not
/// know whether it is talking to the API or running inside it.
/// </summary>
public sealed class MessagingApiClient(OrbitHttpClient api) : IMessagingService
{
    private const string Route = "api/messaging";

    public Task<MessagingStatusDto> GetStatusAsync(CancellationToken ct = default)
        => api.GetAsync<MessagingStatusDto>($"{Route}/status", ct);

    public Task<MessagingStatusDto> UpdateAsync(UpdateMessagingSettingsRequest request,
        CancellationToken ct = default)
        => api.PutAsync<MessagingStatusDto>($"{Route}/settings", request, ct);

    public Task<MessagingAvailabilityDto> AvailabilityAsync(CancellationToken ct = default)
        => api.GetAsync<MessagingAvailabilityDto>($"{Route}/availability", ct);

    public Task<MessagingTestResultDto> TestSmsAsync(CancellationToken ct = default)
        => api.PostAsync<MessagingTestResultDto>($"{Route}/test/sms", null, ct);

    public Task<MessagingTestResultDto> TestEmailAsync(CancellationToken ct = default)
        => api.PostAsync<MessagingTestResultDto>($"{Route}/test/email", null, ct);

    public Task<MessagingStatusDto> SyncEmailWebhookAsync(CancellationToken ct = default)
        => api.PostAsync<MessagingStatusDto>($"{Route}/settings/webhook", null, ct);

    public Task<MessagePreviewDto> PreviewAsync(SendMessageRequest request, CancellationToken ct = default)
        => api.PostAsync<MessagePreviewDto>($"{Route}/preview", request, ct);

    public Task<SendMessageResultDto> SendAsync(SendMessageRequest request, CancellationToken ct = default)
        => api.PostAsync<SendMessageResultDto>($"{Route}/send", request, ct);

    public Task<SendMessageResultDto> SendBulkAsync(SendBulkMessageRequest request, CancellationToken ct = default)
        => api.PostAsync<SendMessageResultDto>($"{Route}/send/bulk", request, ct);

    public Task<PagedResult<OutboundMessageDto>> ListAsync(MessageFilters filters, CancellationToken ct = default)
        => api.GetAsync<PagedResult<OutboundMessageDto>>(api.Url(Route, filters), ct);

    public Task<MessageCountersDto> CountersAsync(MessageFilters filters, CancellationToken ct = default)
        => api.GetAsync<MessageCountersDto>(api.Url($"{Route}/counters", filters), ct);

    public Task<OutboundMessageDetailDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<OutboundMessageDetailDto>($"{Route}/{id}", ct);

    public Task<OutboundMessageDetailDto> RefreshStatusAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<OutboundMessageDetailDto>($"{Route}/{id}/refresh", null, ct);

    public Task<OutboundMessageDto> CancelAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<OutboundMessageDto>($"{Route}/{id}/cancel", null, ct);
}
