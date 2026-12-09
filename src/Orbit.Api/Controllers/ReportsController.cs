using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class ReportsController(IReportService reports) : ControllerBase
{
    /// <summary>Every report block in one call; the window comes from ReportQuery.Period unless both fromUtc and toUtc are supplied.</summary>
    [HttpGet("summary")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(ReportSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.SummaryAsync(query, ct));

    /// <summary>Lead volume, conversion and won value per source, ranked by the service.</summary>
    [HttpGet("leads-by-source")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(IReadOnlyList<LeadsBySourceReportDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> LeadsBySource([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.LeadsBySourceAsync(query, ct));

    /// <summary>Open pipeline per stage, including the probability-weighted value in the default currency.</summary>
    [HttpGet("opportunities-by-stage")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(IReadOnlyList<StageDistributionReportDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> OpportunitiesByStage([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.OpportunitiesByStageAsync(query, ct));

    /// <summary>One row per representative, and an ownerId in the query narrows the whole report to that person.</summary>
    [HttpGet("team-performance")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(IReadOnlyList<SalespersonPerformanceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> TeamPerformance([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.TeamPerformanceAsync(query, ct));

    /// <summary>Call outcomes with the daily and per-owner series used by the charts.</summary>
    [HttpGet("call-activity")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(CallActivityReportDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CallActivity([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.CallActivityAsync(query, ct));

    /// <summary>Lead to qualified to proposal to negotiation to won, counted inside the requested window.</summary>
    [HttpGet("funnel")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(ConversionFunnelDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Funnel([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.FunnelAsync(query, ct));

    /// <summary>Won and lost counts with values, average deal size, cycle length and the lost-reason breakdown.</summary>
    [HttpGet("won-lost")]
    [RequirePermission(Permissions.ReportsView)]
    [ProducesResponseType(typeof(WonLostReportDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> WonLost([FromQuery] ReportQuery query, CancellationToken ct)
        => Ok(await reports.WonLostAsync(query, ct));

    /// <summary>Needs reports.export and, because the service re-runs the read, reports.view too; only these kinds are
    /// exportable: leads-by-source, opportunities-by-stage, team-performance, calls, funnel, won-lost, and an omitted
    /// or unknown format is served as CSV.</summary>
    [HttpGet("export")]
    [RequirePermission(Permissions.ReportsExport)]
    [Produces("application/octet-stream")]
    public async Task<IActionResult> Export([FromQuery] string reportKind, [FromQuery] ExportFormat format,
        [FromQuery] ReportQuery query, CancellationToken ct)
    {
        var result = await reports.ExportAsync(reportKind, query, format, ct);
        return File(result.Content, result.ContentType, result.FileName);
    }
}
