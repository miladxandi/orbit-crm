using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>HTTP twin of the server-side <see cref="IWebhookService"/>.</summary>
public sealed class WebhookApiClient(OrbitHttpClient api) : IWebhookService
{
    private const string Route = "api/settings/webhooks";

    public Task<IReadOnlyList<WebhookEventOptionDto>> CatalogAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<WebhookEventOptionDto>>($"{Route}/events", ct);

    public Task<IReadOnlyList<WebhookEndpointDto>> ListAsync(CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<WebhookEndpointDto>>(Route, ct);

    public Task<CreatedWebhookEndpointDto> CreateAsync(UpsertWebhookEndpointRequest request,
        CancellationToken ct = default) => api.PostAsync<CreatedWebhookEndpointDto>(Route, request, ct);

    public Task<WebhookEndpointDto> UpdateAsync(Guid id, UpsertWebhookEndpointRequest request,
        CancellationToken ct = default) => api.PutAsync<WebhookEndpointDto>($"{Route}/{id}", request, ct);

    public Task<CreatedWebhookEndpointDto> RotateSecretAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<CreatedWebhookEndpointDto>($"{Route}/{id}/rotate", null, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => api.DeleteAsync($"{Route}/{id}", ct);

    public Task<WebhookDeliveryDto> TestAsync(Guid id, CancellationToken ct = default)
        => api.PostAsync<WebhookDeliveryDto>($"{Route}/{id}/test", null, ct);

    public Task<IReadOnlyList<WebhookDeliveryDto>> DeliveriesAsync(Guid id, int take = 50,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<WebhookDeliveryDto>>($"{Route}/{id}/deliveries?take={take}", ct);

    public Task<WebhookDeliveryDto> ResendAsync(Guid deliveryId, CancellationToken ct = default)
        => api.PostAsync<WebhookDeliveryDto>($"{Route}/deliveries/{deliveryId}/resend", null, ct);
}
