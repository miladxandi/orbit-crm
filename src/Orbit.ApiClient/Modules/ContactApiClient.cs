using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>HTTP twin of the server-side <c>ContactService</c>.</summary>
public sealed class ContactApiClient(OrbitHttpClient api) : IContactService
{
    private const string Root = "api/contacts";

    public Task<PagedResult<ContactListItemDto>> ListAsync(ContactFilters filters, CancellationToken ct = default)
        => api.GetAsync<PagedResult<ContactListItemDto>>(api.Url(Root, filters), ct);

    public Task<ContactTabCounts> CountsAsync(ContactFilters filters, CancellationToken ct = default)
        => api.GetAsync<ContactTabCounts>(api.Url($"{Root}/counts", filters), ct);

    public Task<ContactDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<ContactDto>($"{Root}/{id}", ct);

    public Task<ContactDto> CreateAsync(CreateContactRequest request, CancellationToken ct = default)
        => api.PostAsync<ContactDto>(Root, request, ct);

    public Task<ContactDto> UpdateAsync(Guid id, UpdateContactRequest request, CancellationToken ct = default)
        => api.PutAsync<ContactDto>($"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    public Task<IReadOnlyList<ContactListItemDto>> FindSimilarAsync(string? email, string? name,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<ContactListItemDto>>(
            api.UrlWith($"{Root}/similar", ("email", email), ("name", name)), ct);
}
