using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/dashboard")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class DashboardController(IDashboardService dashboard) : ControllerBase
{
    /// <summary>The home page cards, charts and overdue counters for the caller's own data scope;
    /// omitting both from and to falls back to the current month in UTC.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(DashboardDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] DateTime? from, [FromQuery] DateTime? to,
        CancellationToken ct)
        => Ok(await dashboard.GetAsync(from is { } f && to is { } t ? new DateRange(f, t) : null, ct));
}
