using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

/// <summary>
/// Notes are never a standalone list: every call names the records it is looking at, and the service
/// performs the per-record permission and ownership-scope check for each linked lead, account, contact
/// or deal. The attributes below only gate the general read and write verbs, so a caller who passes a
/// record they may not touch still gets a 403 or 404 from the service.
/// </summary>
[ApiController]
[Route("api/notes")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class NotesController(INoteService notes) : ControllerBase
{
    /// <summary>Returns the note wall for every id passed at once, and answers empty when no id is given.</summary>
    [HttpGet]
    [RequirePermission(Permissions.ActivitiesView)]
    [ProducesResponseType(typeof(IReadOnlyList<NoteDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] Guid? leadId, [FromQuery] Guid? accountId,
        [FromQuery] Guid? contactId, [FromQuery] Guid? opportunityId, CancellationToken ct)
        => Ok(await notes.ListForAsync(leadId, accountId, contactId, opportunityId, ct));

    /// <summary>A note must be attached to at least one record, and its text is capped at 8000 characters.</summary>
    [HttpPost]
    [RequirePermission(Permissions.AccountsEdit)]
    [ProducesResponseType(typeof(NoteDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateNoteRequest request, CancellationToken ct)
    {
        var created = await notes.CreateAsync(request, ct);
        return Created($"/api/notes/{created.Id}", created);
    }

    /// <summary>Edits the text and the pin only: a note keeps the records it was attached to at creation.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.AccountsEdit)]
    [ProducesResponseType(typeof(NoteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, [FromBody] CreateNoteRequest request, CancellationToken ct)
        => Ok(await notes.UpdateAsync(id, request, ct));

    /// <summary>Deleting a note also removes the timeline entry mirroring its text.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.AccountsEdit)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await notes.DeleteAsync(id, ct);
        return NoContent();
    }
}
