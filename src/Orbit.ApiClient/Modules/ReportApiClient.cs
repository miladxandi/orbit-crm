using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>ReportService</c>. Every report binds <see cref="ReportQuery"/> from the
/// query string; the export returns the file bytes because a browser download cannot stream a DTO.
/// </summary>
public sealed class ReportApiClient(OrbitHttpClient api) : IReportService
{
    private const string Root = "api/reports";

    public Task<ReportSummaryDto> SummaryAsync(ReportQuery query, CancellationToken ct = default)
        => api.GetAsync<ReportSummaryDto>(api.Url($"{Root}/summary", query), ct);

    public Task<IReadOnlyList<LeadsBySourceReportDto>> LeadsBySourceAsync(ReportQuery query,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<LeadsBySourceReportDto>>(api.Url($"{Root}/leads-by-source", query), ct);

    public Task<IReadOnlyList<StageDistributionReportDto>> OpportunitiesByStageAsync(ReportQuery query,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<StageDistributionReportDto>>(
            api.Url($"{Root}/opportunities-by-stage", query), ct);

    public Task<IReadOnlyList<SalespersonPerformanceDto>> TeamPerformanceAsync(ReportQuery query,
        CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<SalespersonPerformanceDto>>(api.Url($"{Root}/team-performance", query), ct);

    public Task<CallActivityReportDto> CallActivityAsync(ReportQuery query, CancellationToken ct = default)
        => api.GetAsync<CallActivityReportDto>(api.Url($"{Root}/call-activity", query), ct);

    public Task<ConversionFunnelDto> FunnelAsync(ReportQuery query, CancellationToken ct = default)
        => api.GetAsync<ConversionFunnelDto>(api.Url($"{Root}/funnel", query), ct);

    public Task<WonLostReportDto> WonLostAsync(ReportQuery query, CancellationToken ct = default)
        => api.GetAsync<WonLostReportDto>(api.Url($"{Root}/won-lost", query), ct);

    public async Task<ExportResult> ExportAsync(string reportKind, ReportQuery query, ExportFormat format,
        CancellationToken ct = default)
    {
        var url = QueryBuilder.AppendValues(
            QueryBuilder.Append($"{Root}/export", query),
            ("reportKind", reportKind),
            ("format", format));

        var file = await api.GetBinaryAsync(url, ct);

        return new ExportResult(file.FileName, file.ContentType, file.Content);
    }
}
