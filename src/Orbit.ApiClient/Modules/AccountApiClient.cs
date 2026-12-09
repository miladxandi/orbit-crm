using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>AccountService</c>. Duplicate detection lives on the server; this
/// client only forwards the search the form runs while the user types.
/// </summary>
public sealed class AccountApiClient(OrbitHttpClient api) : IAccountService
{
    private const string Root = "api/accounts";

    public Task<PagedResult<AccountListItemDto>> ListAsync(AccountFilters filters, CancellationToken ct = default)
        => api.GetAsync<PagedResult<AccountListItemDto>>(api.Url(Root, filters), ct);

    public Task<AccountTabCounts> CountsAsync(AccountFilters filters, CancellationToken ct = default)
        => api.GetAsync<AccountTabCounts>(api.Url($"{Root}/counts", filters), ct);

    public Task<AccountDto> GetAsync(Guid id, CancellationToken ct = default)
        => api.GetAsync<AccountDto>($"{Root}/{id}", ct);

    public Task<AccountDto> CreateAsync(CreateAccountRequest request, CancellationToken ct = default)
        => api.PostAsync<AccountDto>(Root, request, ct);

    public Task<AccountDto> UpdateAsync(Guid id, UpdateAccountRequest request, CancellationToken ct = default)
        => api.PutAsync<AccountDto>($"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    public Task<AccountDto> AssignAsync(Guid id, Guid ownerId, CancellationToken ct = default)
        => api.PostAsync<AccountDto>($"{Root}/{id}/assign", new { OwnerId = ownerId }, ct);

    public Task<IReadOnlyList<AccountListItemDto>> FindSimilarAsync(string? name, string? email,
        string? nationalId, CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<AccountListItemDto>>(
            api.UrlWith($"{Root}/similar", ("name", name), ("email", email), ("nationalId", nationalId)), ct);
}
