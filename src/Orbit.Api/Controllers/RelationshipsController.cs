using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/relationships")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class RelationshipsController(IRelationshipService relationships) : ControllerBase
{
    /// <summary>Links a person to a company with a role and budget authority, refusing a second link with the same role and keeping one active primary contact per company.</summary>
    [HttpPost]
    [RequirePermission(Permissions.RelationshipsManage)]
    [ProducesResponseType(typeof(RelationshipDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] UpsertRelationshipRequest request, CancellationToken ct)
    {
        var created = await relationships.CreateAsync(request, ct);
        return CreatedAtAction(nameof(ByAccount), new { accountId = created.AccountId }, created);
    }

    /// <summary>Edits the role, status or authority of a link; moving it to another company or person is refused, so delete it and create the new one.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.RelationshipsManage)]
    [ProducesResponseType(typeof(RelationshipDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpsertRelationshipRequest request,
        CancellationToken ct)
        => Ok(await relationships.UpdateAsync(id, request, ct));

    /// <summary>Ends a link, refused while the person still sits in a buying committee of a deal.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.RelationshipsManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await relationships.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>The people behind a company, primary contact first and then by role.</summary>
    [HttpGet("by-account/{accountId:guid}")]
    [RequirePermission(Permissions.AccountsView)]
    [ProducesResponseType(typeof(IReadOnlyList<RelationshipDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ByAccount(Guid accountId, CancellationToken ct)
        => Ok(await relationships.ForAccountAsync(accountId, ct));

    /// <summary>The companies a person is linked to, primary contact first and then by role.</summary>
    [HttpGet("by-contact/{contactId:guid}")]
    [RequirePermission(Permissions.ContactsView)]
    [ProducesResponseType(typeof(IReadOnlyList<RelationshipDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ByContact(Guid contactId, CancellationToken ct)
        => Ok(await relationships.ForContactAsync(contactId, ct));

    /// <summary>
    /// The map around a company: its people, then the other companies each of them sits at. Far nodes stay inside
    /// the caller's data scope, and the count dropped by the size cap is reported instead of being hidden.
    /// </summary>
    [HttpGet("map/account/{accountId:guid}")]
    [RequirePermission(Permissions.AccountsView)]
    [ProducesResponseType(typeof(RelationshipNetworkDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MapAccount(Guid accountId, CancellationToken ct)
        => Ok(await relationships.AccountNetworkAsync(accountId, ct));

    /// <summary>The same map around a person: their companies, then the other people linked to each of those.</summary>
    [HttpGet("map/contact/{contactId:guid}")]
    [RequirePermission(Permissions.ContactsView)]
    [ProducesResponseType(typeof(RelationshipNetworkDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MapContact(Guid contactId, CancellationToken ct)
        => Ok(await relationships.ContactNetworkAsync(contactId, ct));
}
