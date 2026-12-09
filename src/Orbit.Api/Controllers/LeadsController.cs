using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/leads")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class LeadsController(ILeadService leads) : ControllerBase
{
    /// <summary>Server-side paging, sorting, filtering and search. Sorting is limited to a whitelist.</summary>
    [HttpGet]
    [RequirePermission(Permissions.LeadsView)]
    [ProducesResponseType(typeof(PagedResult<LeadListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] LeadFilters filters, CancellationToken ct)
        => Ok(await leads.ListAsync(filters, ct));

    /// <summary>Tab counters for the same base filter, so the badges match the table.</summary>
    [HttpGet("counts")]
    [RequirePermission(Permissions.LeadsView)]
    [ProducesResponseType(typeof(LeadTabCounts), StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts([FromQuery] LeadFilters filters, CancellationToken ct)
        => Ok(await leads.CountsAsync(filters, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.LeadsView)]
    [ProducesResponseType(typeof(LeadDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await leads.GetAsync(id, ct));

    [HttpPost]
    [RequirePermission(Permissions.LeadsCreate)]
    [ProducesResponseType(typeof(LeadDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateLeadRequest request, CancellationToken ct)
    {
        var created = await leads.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.LeadsEdit)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateLeadRequest request, CancellationToken ct)
        => Ok(await leads.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.LeadsDelete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await leads.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Hand the lead to another representative; requires the assign permission.</summary>
    [HttpPost("{id:guid}/assign")]
    [RequirePermission(Permissions.LeadsAssign)]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignRequest request, CancellationToken ct)
        => Ok(await leads.AssignAsync(id, request.OwnerId, ct));

    [HttpPost("{id:guid}/status")]
    [RequirePermission(Permissions.LeadsEdit)]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] LeadStatusRequest request, CancellationToken ct)
        => Ok(await leads.SetStatusAsync(id, request.Status, ct));

    [HttpPost("{id:guid}/follow-up")]
    [RequirePermission(Permissions.LeadsEdit)]
    public async Task<IActionResult> SetFollowUp(Guid id, [FromBody] FollowUpRequest request, CancellationToken ct)
        => Ok(await leads.SetFollowUpAsync(id, request.FollowUpAtUtc, ct));

    /// <summary>
    /// Turns the lead into a customer, a person and (optionally) a deal in one transaction,
    /// moving its notes, calls, tasks and timeline along without duplicating anyone.
    /// </summary>
    [HttpPost("{id:guid}/convert")]
    [RequirePermission(Permissions.LeadsConvert)]
    [ProducesResponseType(typeof(ConvertLeadResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> Convert(Guid id, [FromBody] ConvertLeadRequest request, CancellationToken ct)
        => Ok(await leads.ConvertAsync(id, request, ct));

    public sealed record AssignRequest(Guid OwnerId);

    public sealed record LeadStatusRequest(LeadStatus Status);

    public sealed record FollowUpRequest(DateTime? FollowUpAtUtc);
}
