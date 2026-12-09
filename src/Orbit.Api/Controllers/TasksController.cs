using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/tasks")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class TasksController(ITaskService tasks) : ControllerBase
{
    /// <summary>Server-side paging, sorting, filtering and search, with an overdue-only tab.</summary>
    [HttpGet]
    [RequirePermission(Permissions.TasksView)]
    [ProducesResponseType(typeof(PagedResult<TaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] TaskFilters filters, CancellationToken ct)
        => Ok(await tasks.ListAsync(filters, ct));

    /// <summary>One task with the records it is linked to and whether it is already overdue.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.TasksView)]
    [ProducesResponseType(typeof(TaskDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await tasks.GetAsync(id, ct));

    /// <summary>Creates an open task owned by the caller unless another owner within the data scope is given; the due date must be within five years either way.</summary>
    [HttpPost]
    [RequirePermission(Permissions.TasksManage)]
    [ProducesResponseType(typeof(TaskDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateTaskRequest request, CancellationToken ct)
    {
        var created = await tasks.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Replaces the task fields and its status, keeping the current owner when none is sent; the reminder follows the saved state.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.TasksManage)]
    [ProducesResponseType(typeof(TaskDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTaskRequest request, CancellationToken ct)
        => Ok(await tasks.UpdateAsync(id, request, ct));

    /// <summary>Closes the task and dismisses its pending reminder; completing a task that is already completed changes nothing.</summary>
    [HttpPost("{id:guid}/complete")]
    [RequirePermission(Permissions.TasksManage)]
    [ProducesResponseType(typeof(TaskDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct) => Ok(await tasks.CompleteAsync(id, ct));

    /// <summary>Puts a completed or cancelled task back to open and reschedules its reminder.</summary>
    [HttpPost("{id:guid}/reopen")]
    [RequirePermission(Permissions.TasksManage)]
    [ProducesResponseType(typeof(TaskDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reopen(Guid id, CancellationToken ct) => Ok(await tasks.ReopenAsync(id, ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.TasksManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await tasks.DeleteAsync(id, ct);
        return NoContent();
    }
}
