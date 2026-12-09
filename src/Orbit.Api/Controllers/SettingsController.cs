using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

/// <summary>
/// Reads are gated with the permission of the module that consumes the list — deals need the pipeline stages
/// and the currency rate table, leads need the sources, and the workspace and money summaries are open to any
/// signed-in user — while every write needs settings.manage. The service repeats the same demand, so the two
/// layers never disagree about who may change a line.
/// </summary>
[ApiController]
[Route("api/settings")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class SettingsController(ISettingsService settings) : ControllerBase
{
    /// <summary>The single workspace row: name, time zone, default currency, week start and reminder timing.</summary>
    [HttpGet("workspace")]
    [ProducesResponseType(typeof(WorkspaceSettingsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkspace(CancellationToken ct) => Ok(await settings.GetWorkspaceAsync(ct));

    /// <summary>Replacing the workspace settings requires the default currency to be an active defined one.</summary>
    [HttpPut("workspace")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(WorkspaceSettingsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateWorkspace([FromBody] UpdateWorkspaceSettingsRequest request,
        CancellationToken ct) => Ok(await settings.UpdateWorkspaceAsync(request, ct));

    /// <summary>Currencies with their rates and the stamp the money formatter uses to know when to refresh.</summary>
    [HttpGet("money")]
    [ProducesResponseType(typeof(MoneyContextDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMoney(CancellationToken ct) => Ok(await settings.GetMoneyContextAsync(ct));

    /// <summary>
    /// Reads the configured feed and applies it now. A feed that is down answers a normal 200 with
    /// <c>Ok = false</c>: the stored rates are still good, and the screen needs to say so rather than fail.
    /// </summary>
    [HttpPost("money/refresh")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(FxRefreshResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RefreshRates(CancellationToken ct) => Ok(await settings.RefreshRatesAsync(ct));

    /// <summary>Where the rates come from and whether the worker may move them unattended.</summary>
    [HttpPut("money")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(MoneyContextDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateRates([FromBody] UpdateRatesRequest request, CancellationToken ct)
        => Ok(await settings.UpdateRatesAsync(request, ct));

    /// <summary>The pipeline in board order, each stage carrying its deal count and value in the default currency.</summary>
    [HttpGet("stages")]
    [RequirePermission(Permissions.DealsView)]
    [ProducesResponseType(typeof(IReadOnlyList<PipelineStageDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListStages(CancellationToken ct) => Ok(await settings.ListStagesAsync(ct));

    /// <summary>A stage name must be unique, and a zero sort order is placed at the end of the board.</summary>
    [HttpPost("stages")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(PipelineStageDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateStage([FromBody] UpsertPipelineStageRequest request, CancellationToken ct)
    {
        var created = await settings.CreateStageAsync(request, ct);
        return Created($"/api/settings/stages/{created.Id}", created);
    }

    [HttpPut("stages/{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(PipelineStageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateStage(Guid id, [FromBody] UpsertPipelineStageRequest request,
        CancellationToken ct) => Ok(await settings.UpdateStageAsync(id, request, ct));

    /// <summary>A stage with open deals must be emptied first and a stage with closed deals must be deactivated instead.</summary>
    [HttpDelete("stages/{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    public async Task<IActionResult> DeleteStage(Guid id, CancellationToken ct)
    {
        await settings.DeleteStageAsync(id, ct);
        return NoContent();
    }

    /// <summary>Saves a drag-and-drop of the whole board: the list must hold existing ids exactly once and becomes the new order.</summary>
    [HttpPost("stages/reorder")]
    [RequirePermission(Permissions.SettingsManage)]
    public async Task<IActionResult> ReorderStages([FromBody] ReorderStagesRequest request, CancellationToken ct)
    {
        await settings.ReorderStagesAsync(request.StageIdsInOrder, ct);
        return NoContent();
    }

    [HttpGet("sources")]
    [RequirePermission(Permissions.LeadsView)]
    [ProducesResponseType(typeof(IReadOnlyList<LeadSourceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSources(CancellationToken ct) => Ok(await settings.ListSourcesAsync(ct));

    /// <summary>A source name must be unique; the lead counter is only filled by the list endpoint.</summary>
    [HttpPost("sources")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(LeadSourceDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateSource([FromBody] UpsertLeadSourceRequest request, CancellationToken ct)
    {
        var created = await settings.CreateSourceAsync(request, ct);
        return Created($"/api/settings/sources/{created.Id}", created);
    }

    [HttpPut("sources/{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(LeadSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateSource(Guid id, [FromBody] UpsertLeadSourceRequest request,
        CancellationToken ct) => Ok(await settings.UpdateSourceAsync(id, request, ct));

    /// <summary>A source still set on leads or explaining existing records has to be deactivated rather than deleted.</summary>
    [HttpDelete("sources/{id:guid}")]
    [RequirePermission(Permissions.SettingsManage)]
    public async Task<IActionResult> DeleteSource(Guid id, CancellationToken ct)
    {
        await settings.DeleteSourceAsync(id, ct);
        return NoContent();
    }

    [HttpGet("currencies")]
    [RequirePermission(Permissions.DealsView)]
    [ProducesResponseType(typeof(IReadOnlyList<CurrencyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListCurrencies(CancellationToken ct) => Ok(await settings.ListCurrenciesAsync(ct));

    /// <summary>One call adds or replaces a code, and marking a currency as default moves it off the previous one.</summary>
    [HttpPost("currencies")]
    [RequirePermission(Permissions.SettingsManage)]
    [ProducesResponseType(typeof(CurrencyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertCurrency([FromBody] UpsertCurrencyRequest request, CancellationToken ct)
        => Ok(await settings.UpsertCurrencyAsync(request, ct));

    /// <summary>The workspace default and any currency used by a lead or a deal cannot be deleted; deactivate them instead.</summary>
    [HttpDelete("currencies/{code}")]
    [RequirePermission(Permissions.SettingsManage)]
    public async Task<IActionResult> DeleteCurrency(string code, CancellationToken ct)
    {
        await settings.DeleteCurrencyAsync(code, ct);
        return NoContent();
    }

    public sealed record ReorderStagesRequest(IReadOnlyList<Guid> StageIdsInOrder);
}
