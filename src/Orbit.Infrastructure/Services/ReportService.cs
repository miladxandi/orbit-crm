using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Common;

namespace Orbit.Infrastructure.Services;

public class ReportService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), IReportService
{
    private const string Unspecified = "تعیین‌نشده";

    public async Task<IReadOnlyList<LeadsBySourceReportDto>> LeadsBySourceAsync(ReportQuery query,
        CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);

        // Value is the estimated worth of the leads themselves; grouping by currency in
        // SQL lets the per-group conversion stay exact (rate * sum == sum of rate * rows).
        var leadRows = await ScopeFor(Db.Leads.AsNoTracking(), query.OwnerId)
            .Where(l => l.CreatedAtUtc >= from && l.CreatedAtUtc < to)
            .GroupBy(l => new { l.LeadSourceId, l.CurrencyCode })
            .Select(g => new
            {
                g.Key.LeadSourceId,
                g.Key.CurrencyCode,
                Leads = g.Count(),
                Converted = g.Count(l => l.IsConverted),
                Value = g.Sum(l => l.EstimatedValue)
            })
            .ToListAsync(ct);

        // Deals inherit the lead source on conversion, so one join already gives the
        // source that produced the revenue.
        var wonRows = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.LeadId != null && o.Status == OpportunityStatus.Won
                        && o.ClosedAtUtc >= from && o.ClosedAtUtc < to)
            .GroupBy(o => new { o.LeadSourceId, o.CurrencyCode })
            .Select(g => new { g.Key.LeadSourceId, Won = g.Count(), Value = g.Sum(o => o.Amount) })
            .ToListAsync(ct);

        var sourceNames = await Db.LeadSources.AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var sourceIds = leadRows.Select(r => r.LeadSourceId)
            .Concat(wonRows.Select(r => r.LeadSourceId))
            .Distinct()
            .ToList();

        var rows = sourceIds.Select(id =>
        {
            var lg = leadRows.Where(r => r.LeadSourceId == id).ToList();
            var leads = lg.Sum(r => r.Leads);
            var converted = lg.Sum(r => r.Converted);
            var won = wonRows.Where(r => r.LeadSourceId == id).Sum(r => r.Won);
            return new LeadsBySourceReportDto(id, Name(id), leads, converted, won,
                Pct(won, leads), Pct(converted, leads),
                lg.Sum(r => money.ToDefault(r.Value, r.CurrencyCode)));

            string Name(Guid? sourceId) => sourceId is { } sid && sourceNames.TryGetValue(sid, out var name)
                ? name
                : Unspecified;
        }).OrderByDescending(r => r.Leads).ThenBy(r => r.SourceName).ToList();

        return rows;
    }

    public async Task<IReadOnlyList<StageDistributionReportDto>> OpportunitiesByStageAsync(ReportQuery query,
        CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);

        // Current snapshot of open deals plus everything that closed inside the window.
        var grouped = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.Status == OpportunityStatus.Open
                        || (o.ClosedAtUtc >= from && o.ClosedAtUtc < to))
            .GroupBy(o => new { o.StageId, o.CurrencyCode })
            .Select(g => new
            {
                g.Key.StageId,
                g.Key.CurrencyCode,
                Count = g.Count(),
                Value = g.Sum(o => o.Amount),
                Weighted = g.Sum(o => o.Amount * o.Probability / 100m)
            })
            .ToListAsync(ct);

        var stages = await Db.PipelineStages.AsNoTracking()
            .OrderBy(s => s.SortOrder)
            .Select(s => new { s.Id, s.Name, s.Color, s.Probability })
            .ToListAsync(ct);

        return stages.Select(s =>
        {
            var rows = grouped.Where(g => g.StageId == s.Id).ToList();
            return new StageDistributionReportDto(s.Id, s.Name, s.Color, rows.Sum(r => r.Count),
                rows.Sum(r => r.Value),
                rows.Sum(r => money.ToDefault(r.Value, r.CurrencyCode)),
                rows.Sum(r => money.ToDefault(r.Weighted, r.CurrencyCode)), s.Probability);
        }).ToList();
    }

    public async Task<IReadOnlyList<SalespersonPerformanceDto>> TeamPerformanceAsync(ReportQuery query,
        CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);

        var wonRaw = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.Status == OpportunityStatus.Won && o.ClosedAtUtc >= from && o.ClosedAtUtc < to)
            .GroupBy(o => new { o.OwnerId, o.CurrencyCode })
            .Select(g => new { g.Key.OwnerId, g.Key.CurrencyCode, Count = g.Count(), Value = g.Sum(o => o.Amount) })
            .ToListAsync(ct);

        var lostByOwner = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.Status == OpportunityStatus.Lost && o.ClosedAtUtc >= from && o.ClosedAtUtc < to)
            .GroupBy(o => o.OwnerId)
            .Select(g => new { OwnerId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var openRaw = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.Status == OpportunityStatus.Open)
            .GroupBy(o => new { o.OwnerId, o.CurrencyCode })
            .Select(g => new { g.Key.OwnerId, g.Key.CurrencyCode, Count = g.Count(), Value = g.Sum(o => o.Amount) })
            .ToListAsync(ct);

        var callStats = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.ScheduledAtUtc >= from && c.ScheduledAtUtc < to)
            .GroupBy(c => c.OwnerId)
            .Select(g => new
            {
                OwnerId = g.Key,
                Made = g.Count(c => c.Status == CallStatus.Completed),
                Connected = g.Count(c => c.Outcome == CallOutcome.Connected)
            })
            .ToListAsync(ct);

        // A scheduled follow-up counts as completed when the call chain it produced was
        // itself completed; the EXISTS check is translated by the provider.
        var followUps = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.CompletedAtUtc >= from && c.CompletedAtUtc < to && c.FollowUpAtUtc != null)
            .Select(c => new
            {
                c.OwnerId,
                Done = Db.Calls.Any(f => f.FollowUpOfCallId == c.Id && f.Status == CallStatus.Completed)
            })
            .ToListAsync(ct);

        var names = await UserNamesAsync(ct);
        var members = await ActiveUsers()
            .Select(u => new { u.Id, u.DisplayName, u.Role })
            .ToListAsync(ct);

        var ownerIds = members.Select(m => m.Id)
            .Union(wonRaw.Select(x => x.OwnerId)).Union(lostByOwner.Select(x => x.OwnerId))
            .Union(openRaw.Select(x => x.OwnerId)).Union(callStats.Select(x => x.OwnerId))
            .Union(followUps.Select(x => x.OwnerId))
            .ToList();

        var wonByOwner = wonRaw.GroupBy(x => x.OwnerId)
            .ToDictionary(g => g.Key, g => new
            {
                Count = g.Sum(x => x.Count),
                // Raw total mixes currencies; it is only meaningful when the workspace
                // trades in one currency. RevenueInDefault is always correct.
                Revenue = g.Sum(x => x.Value),
                RevenueInDefault = g.Sum(x => money.ToDefault(x.Value, x.CurrencyCode))
            });

        var openByOwner = openRaw.GroupBy(x => x.OwnerId)
            .ToDictionary(g => g.Key, g => new
            {
                Count = g.Sum(x => x.Count),
                PipelineInDefault = g.Sum(x => money.ToDefault(x.Value, x.CurrencyCode))
            });

        var lostByOwnerDict = lostByOwner.ToDictionary(x => x.OwnerId, x => x.Count);
        var callDict = callStats.ToDictionary(x => x.OwnerId, x => x);
        var followUpDict = followUps.GroupBy(x => x.OwnerId)
            .ToDictionary(g => g.Key, g => new { Scheduled = g.Count(), Completed = g.Count(x => x.Done) });

        var rows = ownerIds.Select(id =>
        {
            var member = members.FirstOrDefault(m => m.Id == id);
            var won = wonByOwner.GetValueOrDefault(id);
            var open = openByOwner.GetValueOrDefault(id);
            var calls = callDict.GetValueOrDefault(id);
            var fu = followUpDict.GetValueOrDefault(id);
            var lost = lostByOwnerDict.GetValueOrDefault(id);

            return new SalespersonPerformanceDto(
                id,
                member?.DisplayName ?? names.GetValueOrDefault(id, "ناشناس"),
                member?.Role.ToString() ?? "—",
                won?.Revenue ?? 0m,
                won?.RevenueInDefault ?? 0m,
                won?.Count ?? 0,
                lost,
                Pct(won?.Count ?? 0, (won?.Count ?? 0) + lost),
                calls?.Made ?? 0,
                calls?.Connected ?? 0,
                Pct(calls?.Connected ?? 0, calls?.Made ?? 0),
                open?.Count ?? 0,
                open?.PipelineInDefault ?? 0m,
                fu?.Completed ?? 0,
                fu?.Scheduled ?? 0,
                Pct(fu?.Completed ?? 0, fu?.Scheduled ?? 0));
        }).OrderByDescending(r => r.RevenueInDefault).ToList();

        return rows;
    }

    public async Task<CallActivityReportDto> CallActivityAsync(ReportQuery query, CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);

        var byStatus = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.ScheduledAtUtc >= from && c.ScheduledAtUtc < to)
            .GroupBy(c => c.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int CountOf(CallStatus status) => byStatus.Where(x => x.Status == status).Sum(x => x.Count);

        var completed = CountOf(CallStatus.Completed);
        var connected = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .CountAsync(c => c.ScheduledAtUtc >= from && c.ScheduledAtUtc < to
                             && c.Outcome == CallOutcome.Connected, ct);

        // Day and month bucketing is client-side (culture labels); only the columns the
        // maths needs are materialised, not whole call graphs.
        var completedRows = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.ScheduledAtUtc >= from && c.ScheduledAtUtc < to && c.Status == CallStatus.Completed)
            .Select(c => new { c.ScheduledAtUtc, c.CompletedAtUtc, c.DurationMinutes })
            .ToListAsync(ct);

        var durations = completedRows.Where(r => r.DurationMinutes != null).Select(r => (decimal)r.DurationMinutes!.Value).ToList();
        var averageDuration = durations.Count == 0 ? 0m : Math.Round(durations.Average(), 1);

        var followUps = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.CompletedAtUtc >= from && c.CompletedAtUtc < to && c.FollowUpAtUtc != null)
            .Select(c => new
            {
                Done = Db.Calls.Any(f => f.FollowUpOfCallId == c.Id && f.Status == CallStatus.Completed)
            })
            .ToListAsync(ct);

        var scheduled = followUps.Count;
        var done = followUps.Count(x => x.Done);

        var perDay = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.ScheduledAtUtc >= from && c.ScheduledAtUtc < to)
            .Select(c => new { c.ScheduledAtUtc, c.Status })
            .ToListAsync(ct);

        var days = (to.Date - from.Date).Days + 1;
        var byMonth = days > 92;
        string FormatKey(DateTime when) => when.ToString(byMonth ? "yyyy-MM" : "MM-dd", CultureInfo.InvariantCulture);

        var byDay = perDay
            .GroupBy(r => FormatKey(r.ScheduledAtUtc))
            .Select(g => new ChartPoint(g.Key, g.Count(x => x.Status == CallStatus.Completed), g.Count()))
            .OrderBy(p => p.Label)
            .ToList();

        var names = await UserNamesAsync(ct);
        var perOwner = await ScopeFor(Db.Calls.AsNoTracking(), query.OwnerId)
            .Where(c => c.ScheduledAtUtc >= from && c.ScheduledAtUtc < to)
            .GroupBy(c => c.OwnerId)
            .Select(g => new
            {
                OwnerId = g.Key,
                Total = g.Count(),
                Completed = g.Count(c => c.Status == CallStatus.Completed)
            })
            .ToListAsync(ct);

        var byOwner = perOwner
            .Select(o => new ChartPoint(names.GetValueOrDefault(o.OwnerId, "ناشناس"), o.Completed, o.Total))
            .OrderByDescending(p => p.Value)
            .ToList();

        return new CallActivityReportDto(
            CountOf(CallStatus.Planned), completed, CountOf(CallStatus.Missed), CountOf(CallStatus.Cancelled),
            Pct(connected, completed), averageDuration,
            scheduled, done, Pct(done, scheduled),
            byDay, byOwner);
    }

    public async Task<ConversionFunnelDto> FunnelAsync(ReportQuery query, CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);

        var leads = await ScopeFor(Db.Leads.AsNoTracking(), query.OwnerId)
            .CountAsync(l => l.CreatedAtUtc >= from && l.CreatedAtUtc < to, ct);
        var qualified = await ScopeFor(Db.Leads.AsNoTracking(), query.OwnerId)
            .CountAsync(l => l.CreatedAtUtc >= from && l.CreatedAtUtc < to
                             && (l.Status == LeadStatus.Qualified || l.Status == LeadStatus.Converted), ct);

        var stages = await Db.PipelineStages.AsNoTracking()
            .Where(s => s.IsActive && !s.IsWon && !s.IsLost)
            .OrderBy(s => s.SortOrder)
            .Select(s => s.SortOrder)
            .ToListAsync(ct);

        // The funnel maps lead lifecycle onto pipeline progress: the third configured
        // open stage stands for "proposal", the fourth for "negotiation". Lost deals keep
        // no record of the stage they died in, so they only count as pipeline entries.
        var proposalSort = stages.Count > 2 ? stages[2] : int.MaxValue;
        var negotiationSort = stages.Count > 3 ? stages[3] : int.MaxValue;

        var dealRows = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.LeadId != null && o.Lead != null
                        && o.Lead.CreatedAtUtc >= from && o.Lead.CreatedAtUtc < to)
            .Select(o => new { o.LeadId, o.Status, Sort = o.Stage != null ? o.Stage.SortOrder : 0 })
            .ToListAsync(ct);

        var reached = dealRows.GroupBy(r => r.LeadId!.Value)
            .ToDictionary(g => g.Key, g => g.Max(r => r.Status switch
            {
                OpportunityStatus.Won => int.MaxValue,
                OpportunityStatus.Lost => int.MinValue,
                _ => r.Sort
            }));

        var proposals = reached.Values.Count(v => v >= proposalSort);
        var negotiations = reached.Values.Count(v => v >= negotiationSort);
        var won = reached.Values.Count(v => v == int.MaxValue);

        var stagesChart = new List<ChartPoint>
        {
            new("سرنخ جدید", leads),
            new("واجد شرایط", qualified),
            new("پیشنهاد", proposals),
            new("مذاکره", negotiations),
            new("برنده", won)
        };

        return new ConversionFunnelDto(stagesChart, Pct(won, leads), leads, qualified, proposals, negotiations, won);
    }

    public async Task<WonLostReportDto> WonLostAsync(ReportQuery query, CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);
        var cycle = await ClosedCycleStatsAsync(OpportunityStatus.Won, from, to, query.OwnerId, ct);
        var lost = await ClosedCycleStatsAsync(OpportunityStatus.Lost, from, to, query.OwnerId, ct);

        var reasons = await ScopeFor(Db.Opportunities.AsNoTracking(), query.OwnerId)
            .Where(o => o.Status == OpportunityStatus.Lost && o.ClosedAtUtc >= from && o.ClosedAtUtc < to
                        && o.LostReason != null)
            .GroupBy(o => o.LostReason)
            .Select(g => new { Reason = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(10)
            .ToListAsync(ct);

        return new WonLostReportDto(
            cycle.Count, lost.Count, cycle.ValueInDefault, lost.ValueInDefault,
            Pct(cycle.Count, cycle.Count + lost.Count), cycle.AverageInDefault, cycle.AverageCycleDays,
            reasons.Select(r => new NameValue(r.Reason ?? Unspecified, r.Count.ToString(CultureInfo.InvariantCulture)))
                .ToList());
    }

    public async Task<ReportSummaryDto> SummaryAsync(ReportQuery query, CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);
        var (from, to) = ResolveRange(query);

        var leadsBySource = await LeadsBySourceAsync(query, ct);
        var stages = await OpportunitiesByStageAsync(query, ct);
        var team = await TeamPerformanceAsync(query, ct);
        var calls = await CallActivityAsync(query, ct);
        var funnel = await FunnelAsync(query, ct);
        var wonLost = await WonLostAsync(query, ct);

        // Revenue and sales-cycle change compare against the immediately preceding
        // window of equal length.
        var previous = new DateRange(from - (to - from), from);
        var wonBefore = await ClosedCycleStatsAsync(OpportunityStatus.Won, previous.FromUtc, previous.ToUtc,
            query.OwnerId, ct);

        var bestSource = leadsBySource
            .Where(s => s.Leads > 0 && (s.LeadToWinRate > 0 || s.LeadToConversionRate > 0))
            .OrderByDescending(s => s.LeadToWinRate).ThenByDescending(s => s.ValueInDefault)
            .FirstOrDefault();

        var revenueChange = wonBefore.Count == 0 && wonLost.Won == 0
            ? 0m
            : ChangePercent(wonLost.WonValueInDefault, wonBefore.ValueInDefault);

        return new ReportSummaryDto(
            RevenueWon: wonLost.WonValueInDefault,
            RevenueWonChangePercent: revenueChange,
            AverageDealSize: wonLost.AverageDealSizeInDefault,
            DealsClosed: wonLost.Won + wonLost.Lost,
            CallsConnected: calls.Completed,
            CallConnectionRate: calls.ConnectionRate,
            SalesCycleDays: wonLost.AverageSalesCycleDays,
            SalesCycleChangeDays: Math.Round(wonLost.AverageSalesCycleDays - wonBefore.AverageCycleDays, 1),
            LeadsBySource: leadsBySource,
            BestSourceLabel: bestSource?.SourceName ?? Unspecified,
            OpportunitiesByStage: stages,
            TeamPerformance: team,
            Funnel: funnel,
            WonLost: wonLost,
            Calls: calls);
    }

    public async Task<ExportResult> ExportAsync(string reportKind, ReportQuery query, ExportFormat format,
        CancellationToken ct = default)
    {
        Require(Permissions.ReportsExport);

        var kind = (reportKind ?? string.Empty).Trim().ToLowerInvariant();
        var tables = kind switch
        {
            "leads-by-source" => LeadsBySourceTable(await LeadsBySourceAsync(query, ct)),
            "opportunities-by-stage" => StageTable(await OpportunitiesByStageAsync(query, ct)),
            "team-performance" => TeamTable(await TeamPerformanceAsync(query, ct)),
            "calls" => CallsTable(await CallActivityAsync(query, ct)),
            "funnel" => FunnelTable(await FunnelAsync(query, ct)),
            "won-lost" => WonLostTable(await WonLostAsync(query, ct)),
            _ => throw new DomainRuleException($"گزارش ناشناخته: {reportKind}")
        };

        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return format == ExportFormat.Excel
            // Chosen over a fake .xlsx: SpreadsheetML 2.03 is a real, openable Excel
            // document that needs no spreadsheet library in the dependency tree.
            ? SpreadsheetMlExport.Build(kind, today, tables)
            : CsvExport.Build(kind, today, tables);
    }

    private sealed record ClosedStats(int Count, decimal ValueInDefault, decimal AverageInDefault,
        decimal AverageCycleDays);

    private async Task<ClosedStats> ClosedCycleStatsAsync(OpportunityStatus status, DateTime from, DateTime to,
        Guid? ownerId, CancellationToken ct)
    {
        // Cycle length and the converted average are computed client-side from a minimal
        // projection: date differencing is not portably translatable.
        var rows = await ScopeFor(Db.Opportunities.AsNoTracking(), ownerId)
            .Where(o => o.Status == status && o.ClosedAtUtc >= from && o.ClosedAtUtc < to)
            .Select(o => new { o.Amount, o.CurrencyCode, o.CreatedAtUtc, o.ClosedAtUtc })
            .ToListAsync(ct);

        var value = rows.Sum(r => money.ToDefault(r.Amount, r.CurrencyCode));
        var cycles = rows.Where(r => r.ClosedAtUtc != null)
            .Select(r => (decimal)(r.ClosedAtUtc!.Value - r.CreatedAtUtc).TotalDays)
            .ToList();

        return new ClosedStats(rows.Count, value, rows.Count == 0 ? 0m : Math.Round(value / rows.Count, 2),
            cycles.Count == 0 ? 0m : Math.Round(cycles.Average(), 1));
    }

    private IQueryable<T> ScopeFor<T>(IQueryable<T> query, Guid? ownerId) where T : IOwned
        => ownerId is { } id ? Scoped(query).Where(e => e.OwnerId == id) : Scoped(query);

    private static (DateTime From, DateTime To) ResolveRange(ReportQuery query)
    {
        var now = DateTime.UtcNow;
        var (from, to) = query.Period switch
        {
            ReportPeriod.LastMonth => MonthWindow(now, -1),
            ReportPeriod.ThisQuarter => QuarterWindow(now, 0),
            ReportPeriod.ThisYear => (new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(now.Year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            ReportPeriod.Last30Days => (now.AddDays(-30), now),
            ReportPeriod.Last90Days => (now.AddDays(-90), now),
            // Custom without explicit bounds behaves like this month.
            ReportPeriod.Custom => MonthWindow(now, 0),
            _ => MonthWindow(now, 0)
        };

        if (query.FromUtc is { } explicitFrom) from = explicitFrom;
        if (query.ToUtc is { } explicitTo) to = explicitTo;
        if (to <= from) to = from.AddDays(1);
        return (from, to);
    }

    private static (DateTime From, DateTime To) MonthWindow(DateTime now, int monthOffset)
    {
        var first = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(monthOffset);
        return (first, first.AddMonths(1));
    }

    private static (DateTime From, DateTime To) QuarterWindow(DateTime now, int quarterOffset)
    {
        var first = new DateTime(now.Year, ((now.Month - 1) / 3) * 3 + 1, 1, 0, 0, 0, DateTimeKind.Utc)
            .AddMonths(quarterOffset * 3);
        return (first, first.AddMonths(3));
    }

    private static decimal Pct(decimal part, decimal whole)
        => whole <= 0 ? 0m : Math.Round(part * 100m / whole, 1);

    private static decimal ChangePercent(decimal current, decimal previous)
        => previous == 0 ? 0m : Math.Round((current - previous) * 100m / previous, 1);

    private static string Num(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private List<(string[] Headers, List<string[]> Rows)> LeadsBySourceTable(
        IReadOnlyList<LeadsBySourceReportDto> data)
        =>
        [
            (
                ["منبع", "سرنخ‌ها", "تبدیل‌شده", "برنده", "درصد برد از سرنخ", "درصد تبدیل سرنخ",
                    $"ارزش ({money.DefaultCurrencyCode})"],
                [.. data.Select(d => new[]
                {
                    d.SourceName, Num(d.Leads), Num(d.Converted), Num(d.Won), Num(d.LeadToWinRate),
                    Num(d.LeadToConversionRate), Num(d.ValueInDefault)
                })]
            )
        ];

    private List<(string[] Headers, List<string[]> Rows)> StageTable(
        IReadOnlyList<StageDistributionReportDto> data)
        =>
        [
            (
                ["مرحله", "فرصت‌ها", "ارزش خام", $"ارزش ({money.DefaultCurrencyCode})",
                    $"ارزش وزنی ({money.DefaultCurrencyCode})", "درصد احتمال"],
                [.. data.Select(d => new[]
                {
                    d.StageName, Num(d.Count), Num(d.Value), Num(d.ValueInDefault), Num(d.WeightedInDefault),
                    Num(d.Probability)
                })]
            )
        ];

    private List<(string[] Headers, List<string[]> Rows)> TeamTable(
        IReadOnlyList<SalespersonPerformanceDto> data)
        =>
        [
            (
                ["نام", "نقش", $"درآمد ({money.DefaultCurrencyCode})", "فرصت‌های برنده", "فرصت‌های باخته",
                    "درصد برد", "تماس‌های گرفته‌شده", "تماس‌های متصل‌شده", "درصد اتصال", "فرصت‌های باز",
                    $"خطوط فروش باز ({money.DefaultCurrencyCode})", "پیگیری‌های انجام‌شده", "پیگیری‌های زمان‌بندی‌شده",
                    "درصد تکمیل پیگیری"],
                [.. data.Select(d => new[]
                {
                    d.Name, d.Role, Num(d.RevenueInDefault), Num(d.DealsWon), Num(d.DealsLost), Num(d.WinRate),
                    Num(d.CallsMade), Num(d.CallsConnected), Num(d.ConnectionRate), Num(d.OpenDeals),
                    Num(d.OpenPipelineInDefault), Num(d.FollowUpsCompleted), Num(d.FollowUpsScheduled),
                    Num(d.FollowUpCompletionRate)
                })]
            )
        ];

    private List<(string[] Headers, List<string[]> Rows)> CallsTable(CallActivityReportDto data)
        =>
        [
            (
                ["معیار", "مقدار"],
                [
                    ["برنامه‌ریزی‌شده", Num(data.Planned)],
                    ["انجام‌شده", Num(data.Completed)],
                    ["بی‌پاسخ", Num(data.Missed)],
                    ["لغوشده", Num(data.Cancelled)],
                    ["درصد اتصال", Num(data.ConnectionRate)],
                    ["میانگین مدت (دقیقه)", Num(data.AverageDurationMinutes)],
                    ["پیگیری‌های زمان‌بندی‌شده", Num(data.FollowUpsScheduled)],
                    ["پیگیری‌های انجام‌شده", Num(data.FollowUpsCompleted)],
                    ["درصد تکمیل پیگیری", Num(data.FollowUpCompletionRate)]
                ]
            ),
            (["روز", "انجام‌شده", "تماس‌ها"], [.. data.ByDay.Select(p => new[] { p.Label, Num(p.Value), Num(p.Count ?? 0) })]),
            (["مسئول", "انجام‌شده", "تماس‌ها"], [.. data.ByOwner.Select(p => new[] { p.Label, Num(p.Value), Num(p.Count ?? 0) })])
        ];

    private List<(string[] Headers, List<string[]> Rows)> FunnelTable(ConversionFunnelDto data)
        =>
        [
            (["مرحله", "سرنخ‌ها"], [.. data.Stages.Select(p => new[] { p.Label, Num(p.Value) })]),
            (["درصد تبدیل کلی"], [[Num(data.OverallConversionRate)]])
        ];

    private List<(string[] Headers, List<string[]> Rows)> WonLostTable(WonLostReportDto data)
        =>
        [
            (
                ["معیار", "مقدار"],
                [
                    ["برنده", Num(data.Won)],
                    ["باخته", Num(data.Lost)],
                    [$"ارزش برنده ({money.DefaultCurrencyCode})", Num(data.WonValueInDefault)],
                    [$"ارزش باخته ({money.DefaultCurrencyCode})", Num(data.LostValueInDefault)],
                    ["درصد برد", Num(data.WinRate)],
                    [$"میانگین ارزش فرصت ({money.DefaultCurrencyCode})", Num(data.AverageDealSizeInDefault)],
                    ["میانگین چرخه فروش (روز)", Num(data.AverageSalesCycleDays)]
                ]
            ),
            (["دلیل باخت", "تعداد"],
                [.. data.LostReasons.Select(r => new[] { r.Label, r.Value })])
        ];

    private static class CsvExport
    {
        public static ExportResult Build(string kind, string date, IEnumerable<(string[] Headers, List<string[]> Rows)> tables)
        {
            var builder = new StringBuilder();
            foreach (var (headers, rows) in tables)
            {
                AppendRow(builder, headers);
                foreach (var row in rows) AppendRow(builder, row);
                builder.Append("\r\n");
            }

            var body = Encoding.UTF8.GetBytes(builder.ToString());
            // BOM so Excel opens Persian text in the CSV correctly.
            var content = new byte[Encoding.UTF8.GetPreamble().Length + body.Length];
            Encoding.UTF8.GetPreamble().CopyTo(content, 0);
            body.CopyTo(content, Encoding.UTF8.GetPreamble().Length);

            return new ExportResult($"orbit-{kind}-{date}.csv", "text/csv; charset=utf-8", content);
        }

        private static void AppendRow(StringBuilder builder, IEnumerable<string> fields)
        {
            var first = true;
            foreach (var field in fields)
            {
                if (!first) builder.Append(',');
                first = false;
                builder.Append(Escape(field));
            }

            builder.Append("\r\n");
        }

        private static string Escape(string? field)
        {
            var value = field ?? string.Empty;
            if (value.Any(c => c is ',' or '"' or '\r' or '\n') || value != value.Trim())
                return '"' + value.Replace("\"", "\"\"") + '"';
            return value;
        }
    }

    private static class SpreadsheetMlExport
    {
        public static ExportResult Build(string kind, string date, IEnumerable<(string[] Headers, List<string[]> Rows)> tables)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n");
            builder.Append("<?mso-application progid=\"Excel.Sheet\"?>\r\n");
            builder.Append("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" ");
            builder.Append("xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">\r\n");
            builder.Append("<Styles><Style ss:ID=\"Header\"><Font ss:Bold=\"1\"/></Style></Styles>\r\n");
            builder.Append($"<Worksheet ss:Name=\"{XmlEscape(kind)}\"><Table>\r\n");

            foreach (var (headers, rows) in tables)
            {
                AppendRow(builder, headers, true);
                foreach (var row in rows) AppendRow(builder, row, false);
            }

            builder.Append("</Table></Worksheet></Workbook>");
            var content = Encoding.UTF8.GetPreamble();
            var body = Encoding.UTF8.GetBytes(builder.ToString());
            var bytes = new byte[content.Length + body.Length];
            content.CopyTo(bytes, 0);
            body.CopyTo(bytes, content.Length);

            return new ExportResult($"orbit-{kind}-{date}.xls", "application/vnd.ms-excel", bytes);
        }

        private static void AppendRow(StringBuilder builder, IEnumerable<string> fields, bool header)
        {
            builder.Append("<Row>");
            foreach (var field in fields)
            {
                var value = field ?? string.Empty;
                var isNumber = !header &&
                               decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
                builder.Append(header
                    ? "<Cell ss:StyleID=\"Header\"><Data ss:Type=\"String\">"
                    : isNumber
                        ? "<Cell><Data ss:Type=\"Number\">"
                        : "<Cell><Data ss:Type=\"String\">");
                builder.Append(XmlEscape(value));
                builder.Append("</Data></Cell>");
            }

            builder.Append("</Row>\r\n");
        }

        private static string XmlEscape(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '&': builder.Append("&amp;"); break;
                    case '<': builder.Append("&lt;"); break;
                    case '>': builder.Append("&gt;"); break;
                    case '"': builder.Append("&quot;"); break;
                    case '\'': builder.Append("&apos;"); break;
                    default: builder.Append(c); break;
                }
            }

            return builder.ToString();
        }
    }
}
