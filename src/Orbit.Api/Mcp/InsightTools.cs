using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class InsightTools(ICurrentUser current, IDashboardService dashboard, IReportService reports)
    : OrbitMcpTools(current)
{
    [McpServerTool(Name = "orbit_dashboard", ReadOnly = true)]
    [Description("The KPI cards the home screen shows: pipeline value, weighted forecast, calls, new leads " +
                 "and closed deals for the window. Needs reports.view.")]
    public Task<DashboardDto> Dashboard(
        [Description("Window start, ISO-8601 UTC. Leave both empty for the current month.")]
        string? fromUtc = null,
        [Description("Window end, ISO-8601 UTC.")] string? toUtc = null,
        CancellationToken ct = default)
    {
        var from = OptionalUtc(fromUtc, "fromUtc");
        var to = OptionalUtc(toUtc, "toUtc");
        var range = from is { } f && to is { } t ? new DateRange(f, t) : null;
        return dashboard.GetAsync(range, ct);
    }

    [McpServerTool(Name = "orbit_report_summary", ReadOnly = true)]
    [Description("Overall numbers for a period: leads created and converted, calls, deals won/lost, " +
                 "revenue and conversion rate.")]
    public Task<ReportSummaryDto> Summary(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("Only this representative's numbers, user id (GUID).")] string? ownerId = null,
        [Description("Required with period=Custom: window start, ISO-8601 UTC.")] string? fromUtc = null,
        [Description("Required with period=Custom: window end, ISO-8601 UTC.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.SummaryAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    [McpServerTool(Name = "orbit_report_leads_by_source", ReadOnly = true)]
    [Description("Lead volume and conversion per source (instagram, نمایشگاه, ...) — which channels pay off.")]
    public Task<IReadOnlyList<LeadsBySourceReportDto>> LeadsBySource(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("user id (GUID).")] string? ownerId = null,
        [Description("period=Custom only.")] string? fromUtc = null,
        [Description("period=Custom only.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.LeadsBySourceAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    [McpServerTool(Name = "orbit_report_deals_by_stage", ReadOnly = true)]
    [Description("How many deals and how much money sit in each pipeline stage right now.")]
    public Task<IReadOnlyList<StageDistributionReportDto>> DealsByStage(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("user id (GUID).")] string? ownerId = null,
        [Description("period=Custom only.")] string? fromUtc = null,
        [Description("period=Custom only.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.OpportunitiesByStageAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    [McpServerTool(Name = "orbit_report_team_performance", ReadOnly = true)]
    [Description("Per-representative scorecard: calls, meetings, new leads, won deals and revenue for the " +
                 "period. Managers see their team, administrators everyone.")]
    public Task<IReadOnlyList<SalespersonPerformanceDto>> TeamPerformance(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("user id (GUID).")] string? ownerId = null,
        [Description("period=Custom only.")] string? fromUtc = null,
        [Description("period=Custom only.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.TeamPerformanceAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    [McpServerTool(Name = "orbit_report_call_activity", ReadOnly = true)]
    [Description("Calling volume per day/person: attempts, connected, no-answer and talk time. The evidence " +
                 "behind the calls module.")]
    public Task<CallActivityReportDto> CallActivity(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("user id (GUID).")] string? ownerId = null,
        [Description("period=Custom only.")] string? fromUtc = null,
        [Description("period=Custom only.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.CallActivityAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    [McpServerTool(Name = "orbit_report_funnel", ReadOnly = true)]
    [Description("Lead → qualified → converted → won funnel with the drop-off percentage at each step.")]
    public Task<ConversionFunnelDto> Funnel(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("user id (GUID).")] string? ownerId = null,
        [Description("period=Custom only.")] string? fromUtc = null,
        [Description("period=Custom only.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.FunnelAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    [McpServerTool(Name = "orbit_report_won_lost", ReadOnly = true)]
    [Description("Won versus lost deals for the period, with the reasons deals were lost.")]
    public Task<WonLostReportDto> WonLost(
        [Description("ThisMonth | LastMonth | ThisQuarter | ThisYear | Last30Days | Last90Days | Custom.")]
        string period = "ThisMonth",
        [Description("user id (GUID).")] string? ownerId = null,
        [Description("period=Custom only.")] string? fromUtc = null,
        [Description("period=Custom only.")] string? toUtc = null,
        CancellationToken ct = default)
        => reports.WonLostAsync(Query(period, ownerId, fromUtc, toUtc), ct);

    private ReportQuery Query(string period, string? ownerId, string? fromUtc, string? toUtc)
    {
        var query = new ReportQuery
        {
            Period = RequiredEnum(period, ReportPeriod.ThisMonth, "period"),
            OwnerId = OptionalGuid(ownerId, "ownerId"),
            FromUtc = OptionalUtc(fromUtc, "fromUtc"),
            ToUtc = OptionalUtc(toUtc, "toUtc")
        };

        if (query.Period == ReportPeriod.Custom && (query.FromUtc is null || query.ToUtc is null))
            throw new DomainRuleException(
                "period=Custom needs fromUtc and toUtc (ISO-8601 UTC).", "bad_argument");

        return query;
    }
}
