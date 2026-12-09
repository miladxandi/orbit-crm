using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/calls")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class CallsController(ICallService calls) : ControllerBase
{
    /// <summary>Server-side paging, sorting, filtering and search; the bucket tab is applied together with the rest of the filter.</summary>
    [HttpGet]
    [RequirePermission(Permissions.CallsView)]
    [ProducesResponseType(typeof(PagedResult<CallListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] CallFilters filters, CancellationToken ct)
        => Ok(await calls.ListAsync(filters, ct));

    /// <summary>Bucket counters for the call board, always computed over the caller's whole scope rather than the current filter.</summary>
    [HttpGet("counts")]
    [RequirePermission(Permissions.CallsView)]
    [ProducesResponseType(typeof(CallBucketCounts), StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts(CancellationToken ct) => Ok(await calls.CountsAsync(ct));

    /// <summary>Combined calls and tasks agenda; <c>day</c> is the calendar day as the client sees it, which the server reads as a UTC day window and defaults to today.</summary>
    [HttpGet("agenda")]
    [RequirePermission(Permissions.CallsView)]
    [ProducesResponseType(typeof(ActivityAgendaDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Agenda([FromQuery(Name = "day")] DateOnly? day, CancellationToken ct)
        => Ok(await calls.AgendaAsync(day, ct));

    /// <summary>One call with its outcome, reminder state and the follow-up chain it belongs to.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.CallsView)]
    [ProducesResponseType(typeof(CallDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await calls.GetAsync(id, ct));

    /// <summary>Plans a call with its reminder; it must be linked to at least one lead, account, contact or deal.</summary>
    [HttpPost]
    [RequirePermission(Permissions.CallsManage)]
    [ProducesResponseType(typeof(CallDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Schedule([FromBody] ScheduleCallRequest request, CancellationToken ct)
    {
        var created = await calls.ScheduleAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Rewrites or reschedules a planned call; a call that is already completed can no longer be edited.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.CallsManage)]
    [ProducesResponseType(typeof(CallDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCallRequest request, CancellationToken ct)
        => Ok(await calls.UpdateAsync(id, request, ct));

    /// <summary>Records the outcome, duration and notes and creates the requested follow-up call or task in the same transaction; the follow-up must be after the call and a cancelled call cannot be completed.</summary>
    [HttpPost("{id:guid}/complete")]
    [RequirePermission(Permissions.CallsManage)]
    [ProducesResponseType(typeof(CallDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Complete(Guid id, [FromBody] CompleteCallRequest request, CancellationToken ct)
        => Ok(await calls.CompleteAsync(id, request, ct));

    /// <summary>Cancels the call and drops its pending reminders; a cancelled call can no longer be completed.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(Permissions.CallsManage)]
    [ProducesResponseType(typeof(CallDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelCallRequest request, CancellationToken ct)
        => Ok(await calls.CancelAsync(id, request, ct));

    /// <summary>Marks a planned call as missed and stamps the completion time with the moment of the answer.</summary>
    [HttpPost("{id:guid}/missed")]
    [RequirePermission(Permissions.CallsManage)]
    [ProducesResponseType(typeof(CallDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Missed(Guid id, CancellationToken ct) => Ok(await calls.MarkMissedAsync(id, ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.CallsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await calls.DeleteAsync(id, ct);
        return NoContent();
    }
}
