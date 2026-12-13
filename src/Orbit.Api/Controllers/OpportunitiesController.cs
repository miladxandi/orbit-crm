using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/opportunities")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class OpportunitiesController(IOpportunityService opportunities) : ControllerBase
{
    /// <summary>Server-side paging, sorting, filtering and search over the deals the caller may see.</summary>
    [HttpGet]
    [RequirePermission(Permissions.DealsView)]
    [ProducesResponseType(typeof(PagedResult<OpportunityListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] OpportunityFilters filters, CancellationToken ct)
        => Ok(await opportunities.ListAsync(filters, ct));

    /// <summary>Tab counters for the same base filter, so the badges match the table.</summary>
    [HttpGet("counts")]
    [RequirePermission(Permissions.DealsView)]
    [ProducesResponseType(typeof(OpportunityTabCounts), StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts([FromQuery] OpportunityFilters filters, CancellationToken ct)
        => Ok(await opportunities.CountsAsync(filters, ct));

    /// <summary>The Kanban payload: every active stage with its open deals, so closed deals never appear on the board.</summary>
    [HttpGet("board")]
    [RequirePermission(Permissions.DealsView)]
    [ProducesResponseType(typeof(PipelineBoardDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Board([FromQuery] OpportunityFilters filters, CancellationToken ct)
        => Ok(await opportunities.BoardAsync(filters, ct));

    /// <summary>The full deal, including its buying committee and the contacts linked to it.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.DealsView)]
    [ProducesResponseType(typeof(OpportunityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await opportunities.GetAsync(id, ct));

    /// <summary>Opens a deal in the chosen stage; an omitted probability adopts that stage's default.</summary>
    [HttpPost]
    [RequirePermission(Permissions.DealsCreate)]
    [ProducesResponseType(typeof(OpportunityDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateOpportunityRequest request, CancellationToken ct)
    {
        var created = await opportunities.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Replaces the deal fields and its linked contacts; moving the stage here also moves the probability unless one is sent.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.DealsEdit)]
    [ProducesResponseType(typeof(OpportunityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateOpportunityRequest request, CancellationToken ct)
        => Ok(await opportunities.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.DealsDelete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await opportunities.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Drags the deal to another stage; the service itself demands a lost reason for a lost stage and the close permission for a won one.</summary>
    [HttpPost("{id:guid}/stage")]
    [RequirePermission(Permissions.DealsEdit)]
    [ProducesResponseType(typeof(OpportunityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> MoveStage(Guid id, [FromBody] MoveStageRequest request, CancellationToken ct)
        => Ok(await opportunities.MoveStageAsync(id, request, ct));

    /// <summary>Sets the next action and its date, which is rejected once the deal is won or lost.</summary>
    [HttpPost("{id:guid}/next-step")]
    [RequirePermission(Permissions.DealsEdit)]
    [ProducesResponseType(typeof(OpportunityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetNextStep(Guid id, [FromBody] UpdateNextStepRequest request,
        CancellationToken ct)
        => Ok(await opportunities.UpdateNextStepAsync(id, request, ct));

    /// <summary>Overwrites the whole buying committee; a contact flagged as decision maker in the relationship keeps that flag.</summary>
    [HttpPost("{id:guid}/committee")]
    [RequirePermission(Permissions.DealsEdit)]
    [ProducesResponseType(typeof(OpportunityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetCommittee(Guid id, [FromBody] UpdateCommitteeRequest request,
        CancellationToken ct)
        => Ok(await opportunities.SetCommitteeAsync(id, request, ct));

    /// <summary>
    /// Gives a deal that has no customer one: creates or links the account, attaches the deal's people to it
    /// and moves the deal's history over. The service itself demands the create permissions when it makes records.
    /// </summary>
    [HttpPost("{id:guid}/convert")]
    [RequirePermission(Permissions.DealsEdit)]
    [ProducesResponseType(typeof(ConvertOpportunityResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ConvertToCustomer(Guid id, [FromBody] ConvertOpportunityRequest request,
        CancellationToken ct)
        => Ok(await opportunities.ConvertToCustomerAsync(id, request, ct));
}
