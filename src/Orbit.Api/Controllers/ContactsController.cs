using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/contacts")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class ContactsController(IContactService contacts) : ControllerBase
{
    /// <summary>Server-side paging, sorting, filtering and search over the people the caller's data scope allows.</summary>
    [HttpGet]
    [RequirePermission(Permissions.ContactsView)]
    [ProducesResponseType(typeof(PagedResult<ContactListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ContactFilters filters, CancellationToken ct)
        => Ok(await contacts.ListAsync(filters, ct));

    /// <summary>Tab counters for the same base filter, so the badges match the table.</summary>
    [HttpGet("counts")]
    [RequirePermission(Permissions.ContactsView)]
    [ProducesResponseType(typeof(ContactTabCounts), StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts([FromQuery] ContactFilters filters, CancellationToken ct)
        => Ok(await contacts.CountsAsync(filters, ct));

    /// <summary>The person's card with the companies they are linked to and the deals they appear in.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.ContactsView)]
    [ProducesResponseType(typeof(ContactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await contacts.GetAsync(id, ct));

    /// <summary>Adds a person, refusing an email another contact already owns, and optionally links the first company in the same transaction.</summary>
    [HttpPost]
    [RequirePermission(Permissions.ContactsCreate)]
    [ProducesResponseType(typeof(ContactDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateContactRequest request, CancellationToken ct)
    {
        var created = await contacts.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Replaces the person's details; the company links are edited through the relationship endpoints.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.ContactsEdit)]
    [ProducesResponseType(typeof(ContactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateContactRequest request, CancellationToken ct)
        => Ok(await contacts.UpdateAsync(id, request, ct));

    /// <summary>Soft-deletes a person, refused while they still sit in an open deal, and closes their remaining company links.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.ContactsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await contacts.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Near matches for the typed email, or name when no email is given, used to warn before a duplicate is saved.</summary>
    [HttpGet("similar")]
    [RequirePermission(Permissions.ContactsView)]
    [ProducesResponseType(typeof(IReadOnlyList<ContactListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Similar([FromQuery] string? email, [FromQuery] string? name,
        CancellationToken ct)
        => Ok(await contacts.FindSimilarAsync(email, name, ct));
}
