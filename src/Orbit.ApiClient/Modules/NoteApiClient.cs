using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>NoteService</c>. The note endpoints take loose link ids rather than a
/// filter object, so the query string is built by name to match the controller exactly.
/// </summary>
public sealed class NoteApiClient(OrbitHttpClient api) : INoteService
{
    private const string Root = "api/notes";

    public Task<IReadOnlyList<NoteDto>> ListForAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<NoteDto>>(
            api.UrlWith(Root, ("leadId", leadId), ("accountId", accountId), ("contactId", contactId),
                ("opportunityId", opportunityId)), ct);

    public Task<NoteDto> CreateAsync(CreateNoteRequest request, CancellationToken ct = default)
        => api.PostAsync<NoteDto>(Root, request, ct);

    public Task<NoteDto> UpdateAsync(Guid id, CreateNoteRequest request, CancellationToken ct = default)
        => api.PutAsync<NoteDto>($"{Root}/{id}", request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);
}
