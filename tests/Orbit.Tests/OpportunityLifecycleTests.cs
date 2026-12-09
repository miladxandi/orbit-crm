using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Tests;

/// <summary>
/// The deal pipeline as a state machine: an open stage adopts the stage probability (unless the
/// caller keeps its own), a won deal needs the closing permission and locks at 100%, and a lost deal
/// cannot be closed without a reason.
/// </summary>
public sealed class OpportunityLifecycleTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private IOpportunityService Admin() => _h.Opportunities(_h.As("admin"));

    private async Task<OpportunityDto> NewDealAsync(decimal amount = 1_000_000_000m,
        string currency = "IRR", Guid? stageId = null, string title = "قرارداد سالانه")
    {
        var admin = _h.As("admin");
        var accountId = (await _h.Accounts(admin).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت " + title + Guid.NewGuid().ToString("N")[..6],
            Type = AccountType.Corporate,
            OwnerId = _h.RepId,
        })).Id;

        return await Admin().CreateAsync(new CreateOpportunityRequest
        {
            Title = title,
            AccountId = accountId,
            StageId = stageId ?? _h.FirstOpenStage(),
            Amount = amount,
            CurrencyCode = currency,
            OwnerId = _h.RepId,
            Priority = Priority.High,
            ExpectedCloseDateUtc = DateTime.UtcNow.AddDays(45),
        });
    }

    [Fact]
    public async Task A_new_deal_starts_open_with_the_stage_probability()
    {
        var deal = await NewDealAsync();
        var row = await _h.RawOpportunity(deal.Id);

        Assert.Equal(OpportunityStatus.Open, row.Status);
        Assert.Null(row.ClosedAtUtc);
        Assert.Null(row.LostReason);
        Assert.Equal(_h.FirstOpenStage(), row.StageId);
        Assert.Equal(deal.Probability, row.Probability);
        Assert.Equal(1_000_000_000m, row.Amount);
        Assert.Equal("IRR", row.CurrencyCode);
    }

    [Fact]
    public async Task Moving_forward_adopts_the_target_stage_probability()
    {
        var deal = await NewDealAsync();
        var moved = await Admin().MoveStageAsync(deal.Id, new MoveStageRequest
        {
            StageId = _h.NegotiationStage(),
        });

        Assert.Equal(_h.NegotiationStage(), moved.StageId);
        Assert.Equal(OpportunityStatus.Open, moved.Status);

        var expected = await _h.Db.PipelineStages.AsNoTracking()
            .Where(s => s.Id == _h.NegotiationStage()).Select(s => s.Probability).SingleAsync();
        Assert.Equal(expected, moved.Probability);
    }

    [Fact]
    public async Task Keep_probability_leaves_the_deal_estimate_alone()
    {
        var deal = await NewDealAsync();
        await Admin().UpdateAsync(deal.Id, new UpdateOpportunityRequest
        {
            Title = deal.Title,
            StageId = deal.StageId,
            CurrencyCode = deal.CurrencyCode,
            Amount = deal.Amount,
            Probability = 73,
            Priority = deal.Priority,
            OwnerId = deal.OwnerId,
        });

        var moved = await Admin().MoveStageAsync(deal.Id, new MoveStageRequest
        {
            StageId = _h.NegotiationStage(),
            KeepProbability = true,
        });

        Assert.Equal(73, moved.Probability);
    }

    [Fact]
    public async Task A_won_deal_locks_at_one_hundred_percent_and_stamps_the_close_date()
    {
        var deal = await NewDealAsync(amount: 2_500_000_000m);
        var won = await Admin().MoveStageAsync(deal.Id, new MoveStageRequest
        {
            StageId = _h.WonStage(),
            ClosedAtUtc = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc),
        });

        var row = await _h.RawOpportunity(deal.Id);
        Assert.Equal(OpportunityStatus.Won, row.Status);
        Assert.Equal(100, row.Probability);
        Assert.Equal(new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc), row.ClosedAtUtc);
        Assert.Equal(_h.WonStage(), row.StageId);
        Assert.Equal(won.Amount, row.Amount);
    }

    [Fact]
    public async Task Winning_needs_the_closing_permission_and_a_representative_does_not_have_it()
    {
        var deal = await NewDealAsync();
        var rep = _h.Opportunities(_h.As("jamie.rivera"));

        // reps can drag a deal along the pipeline but cannot close it
        await rep.MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.NegotiationStage() });

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            rep.MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.WonStage() }));

        Assert.Equal(OpportunityStatus.Open, (await _h.RawOpportunity(deal.Id)).Status);
    }

    [Fact]
    public async Task A_sales_manager_may_close_a_deal()
    {
        var deal = await NewDealAsync();
        var won = await _h.Opportunities(_h.As("alex.morgan"))
            .MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.WonStage() });

        Assert.Equal(OpportunityStatus.Won, won.Status);
        Assert.Equal(100, won.Probability);
    }

    [Fact]
    public async Task A_lost_deal_requires_a_reason()
    {
        var deal = await NewDealAsync();

        var error = await Assert.ThrowsAsync<DomainRuleException>(() =>
            Admin().MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.LostStage() }));

        Assert.Equal("برای بستن فرصت به عنوان «باخته» دلیل آن الزامی است.", error.Message);
        Assert.Equal(OpportunityStatus.Open, (await _h.RawOpportunity(deal.Id)).Status);
    }

    [Fact]
    public async Task A_lost_deal_zeroes_the_probability_and_keeps_the_reason()
    {
        var deal = await NewDealAsync(amount: 4_000_000_000m);
        var lost = await Admin().MoveStageAsync(deal.Id, new MoveStageRequest
        {
            StageId = _h.LostStage(),
            LostReason = "  قیمت بالاتر از رقیب  ",
        });

        var row = await _h.RawOpportunity(deal.Id);
        Assert.Equal(OpportunityStatus.Lost, row.Status);
        Assert.Equal(0, row.Probability);
        Assert.Equal("قیمت بالاتر از رقیب", row.LostReason);
        Assert.NotNull(row.ClosedAtUtc);
        Assert.Equal(0m, lost.WeightedAmount);
    }

    [Fact]
    public async Task Reopening_a_closed_deal_clears_the_outcome()
    {
        var deal = await NewDealAsync();
        await Admin().MoveStageAsync(deal.Id, new MoveStageRequest
        {
            StageId = _h.LostStage(),
            LostReason = "تعویق پروژه مشتری",
        });

        var reopened = await Admin().MoveStageAsync(deal.Id, new MoveStageRequest
        {
            StageId = _h.NegotiationStage(),
        });

        Assert.Equal(OpportunityStatus.Open, reopened.Status);
        Assert.Null(reopened.LostReason);

        var row = await _h.RawOpportunity(deal.Id);
        Assert.Null(row.ClosedAtUtc);
        Assert.Null(row.LostReason);
    }

    [Fact]
    public async Task Weighted_pipeline_multiplies_value_by_probability()
    {
        var deal = await NewDealAsync(amount: 1_000_000_000m, stageId: _h.NegotiationStage());
        var row = await _h.RawOpportunity(deal.Id);

        Assert.Equal(Math.Round(1_000_000_000m * row.Probability / 100m, 2), row.WeightedAmount);
        Assert.Equal(row.WeightedAmount, deal.WeightedAmount);
    }

    [Fact]
    public async Task A_deal_in_another_currency_is_converted_to_the_default_rial()
    {
        var usd = await _h.Db.Currencies.AsNoTracking().SingleAsync(c => c.Code == "USD");
        var deal = await NewDealAsync(amount: 10_000m, currency: "USD", title: "قرارداد ارزی");

        Assert.Equal("USD", deal.CurrencyCode);
        Assert.Equal(10_000m, deal.Amount);

        var expected = 10_000m * usd.ToDefaultRate;
        Assert.InRange(deal.AmountInDefault, expected * 0.99m, expected * 1.01m);
        Assert.True(deal.AmountInDefault > deal.Amount);
    }

    [Fact]
    public async Task A_closed_deal_refuses_a_next_step()
    {
        var deal = await NewDealAsync();
        await Admin().MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.WonStage() });

        var error = await Assert.ThrowsAsync<DomainRuleException>(() =>
            Admin().UpdateNextStepAsync(deal.Id, new UpdateNextStepRequest
            {
                NextAction = "ارسال پیش‌فاکتور",
                NextActionDateUtc = DateTime.UtcNow.AddDays(3),
            }));

        Assert.Equal("فرصت بسته شده است؛ قدم بعدی قابل ثبت نیست.", error.Message);
    }

    [Fact]
    public async Task An_open_deal_records_the_next_action_and_its_date()
    {
        var deal = await NewDealAsync();
        var due = DateTime.UtcNow.AddDays(4);
        var updated = await Admin().UpdateNextStepAsync(deal.Id, new UpdateNextStepRequest
        {
            NextAction = "هماهنگی جلسه نمایش محصول",
            NextActionDateUtc = due,
        });

        Assert.Equal("هماهنگی جلسه نمایش محصول", updated.NextAction);
        Assert.NotNull(updated.NextActionDateUtc);
        Assert.Contains(_h.RawActivities(a => a.OpportunityId == deal.Id && a.Type == ActivityType.FollowUp),
            a => a.Title.Contains("قدم بعدی") || a.Title.Contains("هماهنگی"));
    }

    [Fact]
    public async Task Every_stage_change_lands_in_the_timeline()
    {
        var deal = await NewDealAsync();
        await Admin().MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.NegotiationStage() });
        await Admin().MoveStageAsync(deal.Id, new MoveStageRequest { StageId = _h.WonStage() });

        var moves = _h.RawActivities(a => a.OpportunityId == deal.Id && a.Type == ActivityType.DealUpdate);
        Assert.Equal(2, moves.Count);
        Assert.Contains(moves, a => a.Body!.Contains("→"));
        Assert.Contains(moves, a => a.Title.Contains("برنده شد"));
    }

    [Fact]
    public async Task Deleting_a_deal_is_a_soft_delete_and_the_board_hides_it()
    {
        var deal = await NewDealAsync(title: "قرارداد حذفی");
        await Admin().DeleteAsync(deal.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => Admin().GetAsync(deal.Id));
        Assert.True((await _h.RawOpportunity(deal.Id)).IsDeleted);
        Assert.DoesNotContain(deal.Id, (await Admin().ListAsync(new OpportunityFilters
        {
            PageSize = 200,
        })).Items.Select(d => d.Id));
    }

    [Fact]
    public async Task A_deal_beyond_the_callers_scope_reads_as_missing()
    {
        var deal = await NewDealAsync(title: "قرارداد دیگری");

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Opportunities(_h.As("sam.wilson")).GetAsync(deal.Id));
    }
}
