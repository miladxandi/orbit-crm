using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record MetricCardDto(string Label, decimal Value, string? DisplayValue, decimal? ChangePercent,
    string? ChangeLabel, string? Tone, string? Hint);

public record DashboardDto(
    string GreetingName,
    MetricCardDto TotalRevenue,
    MetricCardDto OpenPipeline,
    MetricCardDto ActiveLeads,
    MetricCardDto WinRate,
    MetricCardDto ActiveCustomers,
    MetricCardDto OpenOpportunities,
    MetricCardDto WonDeals,
    MetricCardDto LostDeals,
    IReadOnlyList<ChartPoint> RevenuePerformance,
    decimal MonthlyRevenueTarget,
    decimal MonthToDateRevenue,
    IReadOnlyList<StageSummaryDto> PipelineSnapshot,
    IReadOnlyList<CallListItemDto> TodaysCalls,
    int OverdueFollowUps,
    int OverdueTasks,
    IReadOnlyList<ActivityDto> RecentActivities,
    IReadOnlyList<OpportunityListItemDto> PriorityOpportunities,
    string DefaultCurrency,
    DateTime GeneratedAtUtc);

public record SalespersonPerformanceDto(
    Guid UserId,
    string Name,
    string Role,
    decimal Revenue,
    decimal RevenueInDefault,
    int DealsWon,
    int DealsLost,
    decimal WinRate,
    int CallsMade,
    int CallsConnected,
    decimal ConnectionRate,
    int OpenDeals,
    decimal OpenPipelineInDefault,
    int FollowUpsCompleted,
    int FollowUpsScheduled,
    decimal FollowUpCompletionRate);

public record LeadsBySourceReportDto(
    Guid? SourceId,
    string SourceName,
    int Leads,
    int Converted,
    int Won,
    decimal LeadToWinRate,
    decimal LeadToConversionRate,
    decimal ValueInDefault);

public record StageDistributionReportDto(
    Guid StageId,
    string StageName,
    string? Color,
    int Count,
    decimal Value,
    decimal ValueInDefault,
    decimal WeightedInDefault,
    int Probability);

public record WonLostReportDto(
    int Won,
    int Lost,
    decimal WonValueInDefault,
    decimal LostValueInDefault,
    decimal WinRate,
    decimal AverageDealSizeInDefault,
    decimal AverageSalesCycleDays,
    IReadOnlyList<NameValue> LostReasons);

public record CallActivityReportDto(
    int Planned,
    int Completed,
    int Missed,
    int Cancelled,
    decimal ConnectionRate,
    decimal AverageDurationMinutes,
    int FollowUpsScheduled,
    int FollowUpsCompleted,
    decimal FollowUpCompletionRate,
    IReadOnlyList<ChartPoint> ByDay,
    IReadOnlyList<ChartPoint> ByOwner);

public record ConversionFunnelDto(IReadOnlyList<ChartPoint> Stages, decimal OverallConversionRate,
    int Leads, int Qualified, int Proposals, int Negotiations, int Won);

public record ReportSummaryDto(
    decimal RevenueWon,
    decimal RevenueWonChangePercent,
    decimal AverageDealSize,
    int DealsClosed,
    int CallsConnected,
    decimal CallConnectionRate,
    decimal SalesCycleDays,
    decimal SalesCycleChangeDays,
    IReadOnlyList<LeadsBySourceReportDto> LeadsBySource,
    string BestSourceLabel,
    IReadOnlyList<StageDistributionReportDto> OpportunitiesByStage,
    IReadOnlyList<SalespersonPerformanceDto> TeamPerformance,
    ConversionFunnelDto Funnel,
    WonLostReportDto WonLost,
    CallActivityReportDto Calls);

public class ReportQuery
{
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public ReportPeriod Period { get; set; } = ReportPeriod.ThisMonth;
    public Guid? OwnerId { get; set; }
}

public enum ReportPeriod
{
    ThisMonth,
    LastMonth,
    ThisQuarter,
    ThisYear,
    Last30Days,
    Last90Days,
    Custom
}
