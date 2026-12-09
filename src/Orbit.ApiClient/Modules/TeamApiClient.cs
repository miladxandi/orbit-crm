using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>TeamService</c>. Who may see which rows is decided by the API from the
/// token's role and scope; this client only asks for the roster and the audit trail.
/// </summary>
public sealed class TeamApiClient(OrbitHttpClient api) : ITeamService
{
    private const string Root = "api/team";

    public Task<IReadOnlyList<TeamMemberDto>> ListAsync(bool includeInactive = false,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<TeamMemberDto>>(api.UrlWith(Root, ("includeInactive", includeInactive)), ct);

    public Task<TeamMemberDto> CreateAsync(UpsertTeamMemberRequest request, CancellationToken ct = default)
        => api.PostAsync<TeamMemberDto>(Root, request, ct);

    public Task<TeamMemberDto> UpdateAsync(Guid id, UpsertTeamMemberRequest request,
        CancellationToken ct = default)
        => api.PutAsync<TeamMemberDto>($"{Root}/{id}", request, ct);

    public Task<TeamMemberDto> SetRoleAsync(Guid id, UserRole role, CancellationToken ct = default)
        => api.PostAsync<TeamMemberDto>($"{Root}/{id}/role", new { Role = role }, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    public Task<IReadOnlyList<AuditLogDto>> AuditAsync(AuditLogFilters filters, CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<AuditLogDto>>(api.Url($"{Root}/audit", filters), ct);
}
