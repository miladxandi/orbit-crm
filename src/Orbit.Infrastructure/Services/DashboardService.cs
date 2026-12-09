using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

public class DashboardService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), IDashboardService
{
    // Jalali (Persian) calendar for the revenue chart labels: buckets stay Gregorian months,
    // only the displayed month name comes from the solar calendar.
    private static readonly PersianCalendar Jalali = new();

    private static readonly string[] JalaliMonthNames =
    [
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    ];

    public async Task<DashboardDto> GetAsync(DateRange? range, CancellationToken ct = default)
    {
        Require(Permissions.ReportsView);

        var now = DateTime.UtcNow;
        var period = range ?? DateRange.ThisMonthUtc(now);
        var previous = new DateRange(period.FromUtc - (period.ToUtc - period.FromUtc), period.FromUtc);
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        var revenue = await WonRevenueAsync(period, ct);
        var revenueBefore = await WonRevenueAsync(previous, ct);
        var lostCount = await ClosedCountAsync(OpportunityStatus.Lost, period, ct);
        var lostCountBefore = await ClosedCountAsync(OpportunityStatus.Lost, previous, ct);

        var openPipeline = await OpenPipelineAsync(ct);
        var openDealCount = await Scoped(Db.Opportunities.AsNoTracking())
            .CountAsync(o => o.Status == OpportunityStatus.Open, ct);

        var activeLeads = await Scoped(Db.Leads.AsNoTracking())
            .CountAsync(l => l.Status != LeadStatus.Converted && l.Status != LeadStatus.Unqualified, ct);
        var newLeadsThisMonth = await Scoped(Db.Leads.AsNoTracking())
            .CountAsync(l => l.CreatedAtUtc >= monthStart, ct);

        var activeCustomers = await Scoped(Db.Accounts.AsNoTracking())
            .CountAsync(a => a.Status == AccountStatus.Active, ct);

        var winRate = WinRate(revenue.Won, lostCount);
        var winRateBefore = WinRate(revenueBefore.Won, lostCountBefore);
        var winRateChange = winRate is { } wr && winRateBefore is { } wrb
            ? Math.Round(wr - wrb, 1)
            : (decimal?)null;

        var revenueSeries = await RevenueSeriesAsync(now, ct);
        var monthlyTarget = await Db.WorkspaceSettings.AsNoTracking()
            .Select(s => s.MonthlyRevenueTarget).FirstOrDefaultAsync(ct);
        var monthToDate = await WonRevenueAsync(new DateRange(monthStart, now), ct);

        var wonValue = await ClosedValueAsync(OpportunityStatus.Won, period, ct);
        var lostValue = await ClosedValueAsync(OpportunityStatus.Lost, period, ct);

        var pipelineSnapshot = await PipelineSnapshotAsync(ct);
        var todaysCalls = await TodaysCallsAsync(now, ct);
        var overdueFollowUps = await OverdueFollowUpsAsync(now, ct);
        var overdueTasks = await Scoped(Db.Tasks.AsNoTracking())
            .CountAsync(t => (t.Status == TaskItemStatus.Open || t.Status == TaskItemStatus.InProgress)
                             && t.DueAtUtc < now, ct);

        var names = await UserNamesAsync(ct);
        var recentActivities = await RecentActivitiesAsync(ct);
        var priorityOpportunities = await PriorityOpportunitiesAsync(names, ct);

        return new DashboardDto(
            GreetingName: Current.DisplayName,
            TotalRevenue: new MetricCardDto("کل درآمد", revenue.Revenue,
                Display(revenue.Revenue), ChangePercent(revenue.Revenue, revenueBefore.Revenue),
                "در مقایسه با دوره قبل", revenue.Revenue >= revenueBefore.Revenue ? "success" : "danger",
                $"بر پایه {revenue.Won} قرارداد برنده‌شده"),
            OpenPipeline: new MetricCardDto("خطوط فروش باز", openPipeline, Display(openPipeline), null, null,
                "info", $"در {openDealCount} فرصت باز"),
            ActiveLeads: new MetricCardDto("سرنخ‌های فعال", activeLeads, null, null, null, "brand",
                $"{newLeadsThisMonth} سرنخ جدید در این ماه"),
            WinRate: new MetricCardDto("نرخ برد", winRate ?? 0m, $"{winRate:0.#}%",
                winRateChange, "واحد درصدی در مقایسه با دوره قبل", winRate >= 50 ? "success" : "warning",
                $"{revenue.Won} برنده از {revenue.Won + lostCount} فرصت بسته‌شده"),
            ActiveCustomers: new MetricCardDto("مشتریان فعال", activeCustomers, null, null, null, "brand",
                null),
            OpenOpportunities: new MetricCardDto("فرصت‌های باز", openDealCount, null, null, null, "info",
                null),
            WonDeals: new MetricCardDto("فرصت‌های برنده", revenue.Won, null, null, null, "success",
                $"{Display(wonValue)} برنده در دوره"),
            LostDeals: new MetricCardDto("فرصت‌های باخته", lostCount, null,
                ChangePercent(lostCount, lostCountBefore), "در مقایسه با دوره قبل", "danger",
                $"{Display(lostValue)} باخته در دوره"),
            RevenuePerformance: revenueSeries,
            MonthlyRevenueTarget: monthlyTarget,
            MonthToDateRevenue: monthToDate.Revenue,
            PipelineSnapshot: pipelineSnapshot,
            TodaysCalls: todaysCalls,
            OverdueFollowUps: overdueFollowUps,
            OverdueTasks: overdueTasks,
            RecentActivities: recentActivities,
            PriorityOpportunities: priorityOpportunities,
            DefaultCurrency: money.DefaultCurrencyCode,
            GeneratedAtUtc: now);
    }

    private async Task<(decimal Revenue, int Won)> WonRevenueAsync(DateRange period, CancellationToken ct)
    {
        // Group by currency in SQL, then convert once per group: ToDefault is a plain
        // rate multiplication, so sum-then-convert equals convert-then-sum.
        var rows = await Scoped(Db.Opportunities.AsNoTracking())
            .Where(o => o.Status == OpportunityStatus.Won
                        && o.ClosedAtUtc >= period.FromUtc && o.ClosedAtUtc < period.ToUtc)
            .GroupBy(o => o.CurrencyCode)
            .Select(g => new { Currency = g.Key, Amount = g.Sum(o => o.Amount), Count = g.Count() })
            .ToListAsync(ct);

        return (rows.Sum(r => money.ToDefault(r.Amount, r.Currency)), rows.Sum(r => r.Count));
    }

    private async Task<int> ClosedCountAsync(OpportunityStatus status, DateRange period, CancellationToken ct)
        => await Scoped(Db.Opportunities.AsNoTracking())
            .CountAsync(o => o.Status == status && o.ClosedAtUtc >= period.FromUtc && o.ClosedAtUtc < period.ToUtc,
                ct);

    private async Task<decimal> ClosedValueAsync(OpportunityStatus status, DateRange period, CancellationToken ct)
    {
        var rows = await Scoped(Db.Opportunities.AsNoTracking())
            .Where(o => o.Status == status && o.ClosedAtUtc >= period.FromUtc && o.ClosedAtUtc < period.ToUtc)
            .GroupBy(o => o.CurrencyCode)
            .Select(g => new { Currency = g.Key, Amount = g.Sum(o => o.Amount) })
            .ToListAsync(ct);

        return rows.Sum(r => money.ToDefault(r.Amount, r.Currency));
    }

    private async Task<decimal> OpenPipelineAsync(CancellationToken ct)
    {
        var rows = await Scoped(Db.Opportunities.AsNoTracking())
            .Where(o => o.Status == OpportunityStatus.Open)
            .GroupBy(o => o.CurrencyCode)
            .Select(g => new { Currency = g.Key, Amount = g.Sum(o => o.Amount) })
            .ToListAsync(ct);

        return rows.Sum(r => money.ToDefault(r.Amount, r.Currency));
    }

    private static decimal? WinRate(int won, int lost)
        => won + lost <= 0 ? null : Math.Round(won * 100m / (won + lost), 1);

    private static decimal? ChangePercent(decimal current, decimal previous)
        => previous == 0 ? null : Math.Round((current - previous) * 100m / previous, 1);

    private static string Display(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<ChartPoint>> RevenueSeriesAsync(DateTime now, CancellationToken ct)
    {
        var first = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-5);

        // Bucketing by calendar month is done client-side: the label needs culture
        // formatting and the conversion needs the cached rate table. Only the three
        // columns required for the maths are materialised, never whole deals.
        var closed = await Scoped(Db.Opportunities.AsNoTracking())
            .Where(o => o.Status == OpportunityStatus.Won && o.ClosedAtUtc >= first)
            .Select(o => new { o.ClosedAtUtc, o.Amount, o.CurrencyCode })
            .ToListAsync(ct);

        var points = new List<ChartPoint>(6);
        for (var i = 0; i < 6; i++)
        {
            var month = first.AddMonths(i);
            var monthEnd = month.AddMonths(1);
            var inMonth = closed.Where(r => r.ClosedAtUtc >= month && r.ClosedAtUtc < monthEnd).ToList();
            points.Add(new ChartPoint(JalaliMonthNames[Jalali.GetMonth(month) - 1],
                inMonth.Sum(r => money.ToDefault(r.Amount, r.CurrencyCode)), inMonth.Count));
        }

        return points;
    }

    private async Task<IReadOnlyList<StageSummaryDto>> PipelineSnapshotAsync(CancellationToken ct)
    {
        var stages = await Db.PipelineStages.AsNoTracking()
            .Where(s => s.IsActive && !s.IsWon && !s.IsLost)
            .OrderBy(s => s.SortOrder)
            .ToListAsync(ct);

        var byStage = await Scoped(Db.Opportunities.AsNoTracking())
            .Where(o => o.Status == OpportunityStatus.Open)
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

        return stages.Select(s =>
        {
            var rows = byStage.Where(r => r.StageId == s.Id).ToList();
            return new StageSummaryDto(s.Id, s.Name, s.Color, rows.Sum(r => r.Count), rows.Sum(r => r.Value),
                rows.Sum(r => money.ToDefault(r.Value, r.CurrencyCode)),
                rows.Sum(r => money.ToDefault(r.Weighted, r.CurrencyCode)),
                s.Probability, s.IsOpen, s.IsWon, s.IsLost, s.SortOrder);
        }).ToList();
    }

    private async Task<IReadOnlyList<CallListItemDto>> TodaysCallsAsync(DateTime now, CancellationToken ct)
    {
        // The day window is the UTC calendar day; the UI renders each time in the
        // workspace zone. Kept deliberately simple until per-user timezones are applied.
        var dayStart = DayStartUtc(now);
        var dayEnd = DayEndUtc(now);

        return await Scoped(Db.Calls.AsNoTracking())
            .Where(c => c.ScheduledAtUtc >= dayStart && c.ScheduledAtUtc < dayEnd)
            .OrderBy(c => c.ScheduledAtUtc)
            .Select(c => new CallListItemDto(
                c.Id, c.Purpose, c.ScheduledAtUtc, c.Direction, c.Status, c.Outcome, c.DurationMinutes,
                c.Notes, c.FollowUpAtUtc, c.ReminderMinutesBefore, c.OwnerId,
                c.Owner != null ? c.Owner.DisplayName : "—",
                c.LeadId, c.Lead != null ? c.Lead.FullName : null,
                c.AccountId, c.Account != null ? c.Account.Name : null,
                c.ContactId, c.Contact != null ? c.Contact.FirstName + " " + c.Contact.LastName : null,
                c.OpportunityId, c.Opportunity != null ? c.Opportunity.Title : null,
                c.Opportunity != null ? c.Opportunity.Amount : null,
                c.Opportunity != null ? c.Opportunity.CurrencyCode : null,
                c.Status == CallStatus.Planned && c.ScheduledAtUtc < now, c.CreatedAtUtc))
            .ToListAsync(ct);
    }

    private async Task<int> OverdueFollowUpsAsync(DateTime now, CancellationToken ct)
    {
        var leads = await Scoped(Db.Leads.AsNoTracking())
            .CountAsync(l => !l.IsConverted && l.FollowUpAtUtc != null && l.FollowUpAtUtc < now, ct);
        var calls = await Scoped(Db.Calls.AsNoTracking())
            .CountAsync(c => c.Status == CallStatus.Planned && c.ScheduledAtUtc < now, ct);
        var deals = await Scoped(Db.Opportunities.AsNoTracking())
            .CountAsync(o => o.Status == OpportunityStatus.Open && o.NextActionDateUtc != null
                             && o.NextActionDateUtc < now, ct);

        return leads + calls + deals;
    }

    /// <summary>
    /// Activity rows carry no owner column, so they are scoped through the records they
    /// point at: visible when at least one linked record is visible. Activities with no
    /// link at all (workspace-level entries) stay visible to everyone.
    /// </summary>
    private IQueryable<Activity> VisibleActivities()
    {
        var leadIds = Scoped(Db.Leads.AsNoTracking()).Select(l => l.Id);
        var accountIds = Scoped(Db.Accounts.AsNoTracking()).Select(a => a.Id);
        var contactIds = Scoped(Db.Contacts.AsNoTracking()).Select(c => c.Id);
        var opportunityIds = Scoped(Db.Opportunities.AsNoTracking()).Select(o => o.Id);

        return Db.Activities.AsNoTracking().Where(a =>
            (a.LeadId != null && leadIds.Contains(a.LeadId.Value)) ||
            (a.AccountId != null && accountIds.Contains(a.AccountId.Value)) ||
            (a.ContactId != null && contactIds.Contains(a.ContactId.Value)) ||
            (a.OpportunityId != null && opportunityIds.Contains(a.OpportunityId.Value)) ||
            (a.LeadId == null && a.AccountId == null && a.ContactId == null && a.OpportunityId == null));
    }

    private async Task<IReadOnlyList<ActivityDto>> RecentActivitiesAsync(CancellationToken ct)
        => await VisibleActivities()
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(10)
            .Select(a => new ActivityDto(
                a.Id, a.Type, a.Title, a.Body, a.OccurredAtUtc, a.PerformedById,
                a.PerformedBy != null ? a.PerformedBy.DisplayName : null,
                a.LeadId, a.Lead != null ? a.Lead.FullName : null,
                a.AccountId, a.Account != null ? a.Account.Name : null,
                a.ContactId, a.Contact != null ? a.Contact.FirstName + " " + a.Contact.LastName : null,
                a.OpportunityId, a.Opportunity != null ? a.Opportunity.Title : null,
                a.CallId, a.TaskId, a.NoteId, a.MetadataJson))
            .ToListAsync(ct);

    private async Task<IReadOnlyList<OpportunityListItemDto>> PriorityOpportunitiesAsync(
        IReadOnlyDictionary<Guid, string> names, CancellationToken ct)
    {
        var rows = await Scoped(Db.Opportunities.AsNoTracking())
            .Where(o => o.Status == OpportunityStatus.Open && o.Priority == Priority.High)
            .OrderByDescending(o => o.Amount)
            .Take(3)
            .Select(o => new
            {
                o.Id, o.Title, o.AccountId,
                AccountName = o.Account != null ? o.Account.Name : null,
                o.LeadId,
                LeadName = o.Lead != null ? o.Lead.FullName : null,
                o.StageId,
                StageName = o.Stage != null ? o.Stage.Name : "—",
                StageColor = o.Stage != null ? o.Stage.Color : null,
                o.Status, o.Amount, o.CurrencyCode, o.Probability, o.ExpectedCloseDateUtc, o.Priority,
                o.OwnerId, o.NextAction, o.NextActionDateUtc, o.CreatedAtUtc
            })
            .ToListAsync(ct);

        return rows.Select(r => new OpportunityListItemDto(
            r.Id, r.Title, r.AccountId, r.AccountName, r.LeadId, r.LeadName, r.StageId, r.StageName,
            r.StageColor, r.Status, r.Amount, r.CurrencyCode,
            money.ToDefault(r.Amount, r.CurrencyCode),
            money.ToDefaultWeighted(r.Amount, r.Probability, r.CurrencyCode),
            r.Probability, r.ExpectedCloseDateUtc, r.Priority, r.OwnerId,
            names.GetValueOrDefault(r.OwnerId, "—"), r.NextAction, r.NextActionDateUtc, r.CreatedAtUtc))
            .ToList();
    }
}
