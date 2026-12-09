using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/team")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class TeamController(ITeamService team) : ControllerBase
{
    /// <summary>
    /// The roster with each member's open deals and pipeline. No permission attribute here on purpose:
    /// every assignee picker in the product needs the list, so the service lets any signed-in user read
    /// it and only adds deactivated people when the caller really holds team.manage.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<TeamMemberDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] bool includeInactive, CancellationToken ct)
        => Ok(await team.ListAsync(includeInactive, ct));

    /// <summary>Creates a login, so the password is mandatory here even though the same body leaves it blank on update.</summary>
    [HttpPost]
    [RequirePermission(Permissions.TeamManage)]
    [ProducesResponseType(typeof(TeamMemberDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] UpsertTeamMemberRequest request, CancellationToken ct)
    {
        var created = await team.CreateAsync(request, ct);
        return Created($"/api/team/{created.Id}", created);
    }

    /// <summary>Blank password keeps the current one, and a member cannot be moved under themselves.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.TeamManage)]
    [ProducesResponseType(typeof(TeamMemberDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpsertTeamMemberRequest request, CancellationToken ct)
        => Ok(await team.UpdateAsync(id, request, ct));

    /// <summary>Promoting or demoting: nobody may change their own role and the last active administrator cannot be demoted.</summary>
    [HttpPost("{id:guid}/role")]
    [RequirePermission(Permissions.TeamManage)]
    [ProducesResponseType(typeof(TeamMemberDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetRole(Guid id, [FromBody] SetRoleRequest request, CancellationToken ct)
        => Ok(await team.SetRoleAsync(id, request.Role, ct));

    /// <summary>Removes the login and leaves the records they own where they are, so history does not move silently.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.TeamManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await team.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Who changed what, newest first, filtered by entity, user, free text and window; needs the separate audit permission.</summary>
    [HttpGet("audit")]
    [RequirePermission(Permissions.AuditView)]
    [ProducesResponseType(typeof(IReadOnlyList<AuditLogDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Audit([FromQuery] AuditLogFilters filters, CancellationToken ct)
        => Ok(await team.AuditAsync(filters, ct));

    public sealed record SetRoleRequest(UserRole Role);
}
