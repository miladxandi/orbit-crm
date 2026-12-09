using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

/// <summary>
/// The feed and the timeline are read-only views of what the caller may already see, so they are gated
/// with activities.view; a manual entry writes into a record, so it is gated with accounts.edit while the
/// service additionally demands the edit permission of each linked lead, contact or deal.
/// </summary>
[ApiController]
[Route("api/activities")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class ActivitiesController(IActivityService activities) : ControllerBase
{
    /// <summary>The combined stream with paging and sorting; counts are only computed when includeCounts is set.</summary>
    [HttpGet("feed")]
    [RequirePermission(Permissions.ActivitiesView)]
    [ProducesResponseType(typeof(ActivityFeedDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Feed([FromQuery] ActivityFilters filters, CancellationToken ct)
        => Ok(await activities.FeedAsync(filters, ct));

    /// <summary>The newest entries touching one record; kind is lead, account, customer, contact, opportunity or deal, and take is capped at 200.</summary>
    [HttpGet("timeline/{kind}/{id:guid}")]
    [RequirePermission(Permissions.ActivitiesView)]
    [ProducesResponseType(typeof(IReadOnlyList<ActivityDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Timeline(string kind, Guid id, CancellationToken ct,
        [FromQuery] int take = 50)
        => Ok(await activities.TimelineAsync(kind, id, take, ct));

    /// <summary>Adds an entry by hand; a kind the service does not accept for people is stored as a note.</summary>
    [HttpPost]
    [RequirePermission(Permissions.AccountsEdit)]
    [ProducesResponseType(typeof(ActivityDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateActivityRequest request, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await activities.AddAsync(request, ct));
}
