using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/search")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class SearchController(IGlobalSearchService search) : ControllerBase
{
    /// <summary>One call for the whole palette: sections the caller has no permission for are simply left out, and an empty term returns empty lists.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(GlobalSearchDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Search([FromQuery] string q, CancellationToken ct, [FromQuery] int take = 5)
        => Ok(await search.SearchAsync(q, take, ct));
}
