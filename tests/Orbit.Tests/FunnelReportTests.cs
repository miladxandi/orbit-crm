using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;

namespace Orbit.Tests;

/// <summary>
/// The funnel now sits on the home page next to the day's work, so it is read by people who never open the
/// reports page. These tests walk one lead all the way to a win and hold the three things that page depends
/// on: every stage counts the lead that reached it, the window means what the tab says it means, and the
/// numbers stay behind the reports permission.
/// </summary>
public sealed class FunnelReportTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private ILeadService Leads() => _h.Leads(_h.As("admin"));

    private IReportService Reports() => _h.Reports(_h.As("admin"));

    private async Task<LeadDto> LeadAsync(string name)
        => await Leads().CreateAsync(new CreateLeadRequest
        {
            FullName = name,
            Type = AccountType.Individual,
            Phone = "0211234567",
            OwnerId = _h.RepId,
            EstimatedValue = 200_000_000m,
            CurrencyCode = "IRR",
        });

    [Fact]
    public async Task A_lead_that_wins_is_counted_in_every_stage_it_reached()
    {
        await LeadAsync("سرنخی که جامانده");

        var qualified = await LeadAsync("سرنخ واجد شرایط");
        await Leads().SetStatusAsync(qualified.Id, LeadStatus.Qualified);

        var winner = await LeadAsync("سرنخی که به قرارداد رسید");
        await Leads().SetStatusAsync(winner.Id, LeadStatus.Qualified);
        var converted = await Leads().ConvertAsync(winner.Id, new ConvertLeadRequest { CreateOpportunity = true });
        await _h.Opportunities(_h.As("admin")).MoveStageAsync(converted.OpportunityId!.Value,
            new MoveStageRequest { StageId = _h.WonStage() });

        var funnel = await Reports().FunnelAsync(new ReportQuery { Period = ReportPeriod.ThisMonth });

        Assert.Equal(3, funnel.Leads);
        Assert.Equal(2, funnel.Qualified);
        Assert.Equal(1, funnel.Won);

        var labels = funnel.Stages.Select(s => s.Label).ToList();
        Assert.Equal(new[] { "سرنخ جدید", "واجد شرایط", "پیشنهاد", "مذاکره", "برنده" }, labels);

        // A deal that reached the win has passed every open stage, so the last three columns all carry it.
        Assert.Equal(new[] { 3m, 2m, 1m, 1m, 1m }, funnel.Stages.Select(s => s.Value).ToList());

        // The chart draws each bar as a share of the widest one; a stage that widens again is a funnel
        // nobody can read.
        Assert.All(funnel.Stages.Zip(funnel.Stages.Skip(1)), pair =>
            Assert.True(pair.First.Value >= pair.Second.Value, $"{pair.First.Label} نباید کمتر از {pair.Second.Label} باشد"));

        Assert.InRange(funnel.OverallConversionRate, 33m, 34m);
    }

    [Fact]
    public async Task A_lead_from_another_window_is_not_in_the_funnel()
    {
        await LeadAsync("سرنخ این ماه");
        var older = await LeadAsync("سرنخ دو سال قبل");

        // Backdating the row is the only way to place a lead outside the window without waiting two years.
        var row = await _h.Db.Leads.SingleAsync(l => l.Id == older.Id);
        row.CreatedAtUtc = DateTime.UtcNow.AddYears(-2);
        await _h.Db.SaveChangesAsync();

        var thisMonth = await Reports().FunnelAsync(new ReportQuery { Period = ReportPeriod.ThisMonth });
        Assert.Equal(1, thisMonth.Leads);

        // The dashboard tabs send an explicit window with Period.Custom; the bounds have to win over the
        // period, or the same card would show two different stories on two screens.
        var wide = await Reports().FunnelAsync(new ReportQuery
        {
            Period = ReportPeriod.Custom,
            FromUtc = DateTime.UtcNow.AddYears(-3),
            ToUtc = DateTime.UtcNow
        });
        Assert.Equal(2, wide.Leads);
    }

    [Fact]
    public async Task The_funnel_stays_behind_the_reports_permission()
    {
        await LeadAsync("سرنخ بی‌مجوز");

        // A representative who may look at leads but was never given reports must not learn the team's
        // conversion numbers from the home page.
        var blind = _h.Reports(CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative, Permissions.LeadsView));
        await Assert.ThrowsAsync<ForbiddenException>(() => blind.FunnelAsync(new ReportQuery()));
    }
}
