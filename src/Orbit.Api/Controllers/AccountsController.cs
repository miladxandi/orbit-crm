using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/accounts")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class AccountsController(IAccountService accounts) : ControllerBase
{
    /// <summary>Server-side paging, sorting, filtering and search over the customers the caller's data scope allows.</summary>
    [HttpGet]
    [RequirePermission(Permissions.AccountsView)]
    [ProducesResponseType(typeof(PagedResult<AccountListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] AccountFilters filters, CancellationToken ct)
        => Ok(await accounts.ListAsync(filters, ct));

    /// <summary>Tab counters for the same base filter, so the badges match the table.</summary>
    [HttpGet("counts")]
    [RequirePermission(Permissions.AccountsView)]
    [ProducesResponseType(typeof(AccountTabCounts), StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts([FromQuery] AccountFilters filters, CancellationToken ct)
        => Ok(await accounts.CountsAsync(filters, ct));

    /// <summary>The full customer card, including its people, deals and money already rolled up in the workspace currency.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.AccountsView)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await accounts.GetAsync(id, ct));

    /// <summary>Adds a customer; a second record with the same name and type is refused so the book stays free of duplicates.</summary>
    [HttpPost]
    [RequirePermission(Permissions.AccountsCreate)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateAccountRequest request, CancellationToken ct)
    {
        var created = await accounts.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Replaces the customer's profile; moving it to Active stamps the date it became a customer.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.AccountsEdit)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateAccountRequest request, CancellationToken ct)
        => Ok(await accounts.UpdateAsync(id, request, ct));

    /// <summary>Deletes a customer, refused while it still has open deals so pipeline is never lost silently.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.AccountsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await accounts.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Hands the customer to another representative, taking its people, deals and calls along to the new owner.</summary>
    [HttpPost("{id:guid}/assign")]
    [RequirePermission(Permissions.AccountsEdit)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignRequest request, CancellationToken ct)
        => Ok(await accounts.AssignAsync(id, request.OwnerId, ct));

    /// <summary>Near matches for the typed name, email or national id, used to warn before a duplicate is saved.</summary>
    [HttpGet("similar")]
    [RequirePermission(Permissions.AccountsView)]
    [ProducesResponseType(typeof(IReadOnlyList<AccountListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Similar([FromQuery] string? name, [FromQuery] string? email,
        [FromQuery] string? nationalId, CancellationToken ct)
        => Ok(await accounts.FindSimilarAsync(name, email, nationalId, ct));

    public sealed record AssignRequest(Guid OwnerId);
}
