using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Webhooks;
using Xunit;

namespace Orbit.Tests;

/// <summary>
/// The queue side of outbound webhooks: which CRM changes become events, what the body says, and what must
/// never be queued. Changes are driven straight through the save pipeline because that is the seam under test —
/// the same interceptor serves a page, an MCP tool and a Telefonchy write alike.
/// </summary>
public sealed class WebhookOutboxTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private IWebhookService Hooks() => _h.Webhooks(_h.As("admin"));

    private async Task<WebhookEndpointDto> Subscribe(params string[] events)
    {
        var created = await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://hooks.example.test/orbit",
            Description = "آزمون",
            Events = [.. events]
        });

        return created.Endpoint;
    }

    private Lead NewLead(string name = "سرنخ آزمون")
    {
        var lead = new Lead { FullName = name, OwnerId = _h.AdminId, City = "تهران" };
        _h.Db.Leads.Add(lead);
        return lead;
    }

    // ---------------------------------------------------------------- the allow-list

    [Fact]
    public async Task a_new_lead_queues_lead_created_only_for_endpoints_that_asked_for_it()
    {
        var watcher = (await Subscribe(WebhookEvents.LeadCreated)).Id;
        var ignore = (await Subscribe(WebhookEvents.CustomerCreated)).Id;

        NewLead();
        await _h.Db.SaveChangesAsync();

        var row = Assert.Single(_h.RawDeliveries());
        Assert.Equal(watcher, row.EndpointId);
        Assert.Equal(WebhookEvents.LeadCreated, row.Event);
        Assert.Equal(WebhookDeliveryStatus.Pending, row.Status);
        Assert.Empty(_h.RawDeliveries(ignore));
    }

    [Fact]
    public async Task nothing_outside_the_allow_list_is_queued()
    {
        await Subscribe(WebhookEvents.LeadCreated, WebhookEvents.DealWon, WebhookEvents.CallCompleted);

        // A note on a lead, a renamed stage and a currency rate are all real writes with no event behind them.
        var lead = NewLead();
        await _h.Db.SaveChangesAsync();

        // The lead itself is the one event this subscription is allowed, so it is the baseline being compared to.
        Assert.Equal(WebhookEvents.LeadCreated, Assert.Single(_h.RawDeliveries()).Event);

        lead.Notes = "تماس گرفتم، بعداً زنگ می‌زند.";
        var stage = await _h.Db.PipelineStages.FirstAsync();
        stage.Name = "مرحلهٔ آزمایشی";
        var currency = await _h.Db.Currencies.FirstAsync();
        currency.ToDefaultRate = 2m;

        await _h.Db.SaveChangesAsync();

        // Still that single row: the three edits above opened no second door to the receiver.
        Assert.Equal(WebhookEvents.LeadCreated, Assert.Single(_h.RawDeliveries()).Event);
    }

    [Fact]
    public async Task qualifying_a_lead_queues_lead_qualified_once()
    {
        await Subscribe(WebhookEvents.LeadQualified);
        var lead = NewLead();
        await _h.Db.SaveChangesAsync();

        lead.Status = LeadStatus.Qualified;
        await _h.Db.SaveChangesAsync();

        Assert.Equal(WebhookEvents.LeadQualified, Assert.Single(_h.RawDeliveries()).Event);

        // Saving the same values again changes nothing, so the receiver is not told it happened twice.
        await _h.Db.SaveChangesAsync();
        Assert.Single(_h.RawDeliveries());
    }

    [Fact]
    public async Task a_stage_move_and_a_win_are_two_events_and_the_move_names_where_it_came_from()
    {
        await Subscribe(WebhookEvents.DealStageMoved, WebhookEvents.DealWon);

        var open = _h.FirstOpenStage();
        var deal = new Opportunity
        {
            Title = "قرارداد سال نو",
            StageId = open,
            OwnerId = _h.AdminId,
            Amount = 500_000_000m
        };
        _h.Db.Opportunities.Add(deal);
        await _h.Db.SaveChangesAsync();

        deal.StageId = _h.Stages["مذاکره"];
        await _h.Db.SaveChangesAsync();

        var moved = Assert.Single(_h.RawDeliveries());
        using (var doc = JsonDocument.Parse(moved.Payload))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(deal.Id.ToString(), data.GetProperty("id").GetString());
            Assert.Equal(deal.StageId.ToString(), data.GetProperty("stageId").GetString());
            Assert.Equal(open.ToString(), data.GetProperty("previousStageId").GetString());
            Assert.Equal("500000000", data.GetProperty("amount").ToString());
            Assert.Equal("IRR", data.GetProperty("currencyCode").GetString());
        }

        deal.Status = OpportunityStatus.Won;
        await _h.Db.SaveChangesAsync();

        var rows = _h.RawDeliveries();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, x => x.Event == WebhookEvents.DealWon);
    }

    [Fact]
    public async Task a_lost_deal_queues_deal_lost_with_the_reason()
    {
        await Subscribe(WebhookEvents.DealLost);

        var deal = new Opportunity
        {
            Title = "فرش اداری",
            StageId = _h.FirstOpenStage(),
            OwnerId = _h.AdminId,
            LostReason = "قیمت رقابتی نبود"
        };
        _h.Db.Opportunities.Add(deal);
        await _h.Db.SaveChangesAsync();

        deal.Status = OpportunityStatus.Lost;
        await _h.Db.SaveChangesAsync();

        var row = Assert.Single(_h.RawDeliveries());
        using var doc = JsonDocument.Parse(row.Payload);
        Assert.Equal("قیمت رقابتی نبود", doc.RootElement.GetProperty("data").GetProperty("lostReason").GetString());
    }

    [Fact]
    public async Task completing_a_call_and_a_task_each_queue_their_event()
    {
        await Subscribe(WebhookEvents.CallCompleted, WebhookEvents.TaskCompleted);

        var call = new Call
        {
            Purpose = "پیگیری پیشنهاد",
            ScheduledAtUtc = DateTime.UtcNow.AddHours(-2),
            OwnerId = _h.AdminId
        };
        var task = new TaskItem
        {
            Title = "ارسال پیش‌فاکتور",
            DueAtUtc = DateTime.UtcNow,
            OwnerId = _h.AdminId
        };
        _h.Db.Calls.Add(call);
        _h.Db.Tasks.Add(task);
        await _h.Db.SaveChangesAsync();

        call.Status = CallStatus.Completed;
        call.Outcome = CallOutcome.Connected;
        call.CompletedAtUtc = DateTime.UtcNow;
        task.Status = TaskItemStatus.Completed;
        await _h.Db.SaveChangesAsync();

        var events = _h.RawDeliveries().Select(x => x.Event).OrderBy(x => x).ToList();
        Assert.Equal([WebhookEvents.CallCompleted, WebhookEvents.TaskCompleted], events);
    }

    // ---------------------------------------------------------------- what must stay quiet

    [Fact]
    public async Task a_soft_delete_queues_nothing()
    {
        await Subscribe(WebhookEvents.LeadCreated);
        var lead = NewLead();
        await _h.Db.SaveChangesAsync();
        var queued = _h.RawDeliveries().Count;

        lead.IsDeleted = true;
        lead.DeletedAtUtc = DateTime.UtcNow;
        await _h.Db.SaveChangesAsync();

        Assert.Equal(queued, _h.RawDeliveries().Count);
    }

    [Fact]
    public async Task a_save_makes_no_webhook_rows_when_nothing_is_listening()
    {
        NewLead();
        await _h.Db.SaveChangesAsync();

        Assert.Empty(_h.RawDeliveries());
    }

    [Fact]
    public async Task a_rolled_back_write_queues_no_event()
    {
        await Subscribe(WebhookEvents.LeadCreated);

        // Handed to the strategy exactly as ServiceBase.InTransactionAsync hands a real write to it: outside
        // that unit, a retrying strategy refuses the transaction, and the audit interceptor's own query inside
        // SaveChanges is the first thing to notice. This is the same bug the lead conversion had.
        await _h.Db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            await using var tx = await _h.Db.Database.BeginTransactionAsync(token);
            NewLead("سرنخ لغو شده");
            await _h.Db.SaveChangesAsync(token);
            await tx.RollbackAsync(token);
        }, CancellationToken.None);

        Assert.Empty(_h.RawDeliveries());
        Assert.Equal(0, await _h.Db.Leads.CountAsync(x => x.FullName == "سرنخ لغو شده"));
    }

    [Fact]
    public async Task disabling_an_endpoint_stops_new_events_without_touching_the_history()
    {
        var endpoint = await Subscribe(WebhookEvents.LeadCreated);
        NewLead("سرنخ اول");
        await _h.Db.SaveChangesAsync();
        Assert.Single(_h.RawDeliveries(endpoint.Id));

        await Hooks().UpdateAsync(endpoint.Id, new UpsertWebhookEndpointRequest
        {
            Url = endpoint.Url,
            Events = [WebhookEvents.LeadCreated],
            IsActive = false
        });

        NewLead("سرنخ دوم");
        await _h.Db.SaveChangesAsync();

        // The history stays readable for a receiver that already got an event; only new traffic stops.
        var rows = _h.RawDeliveries(endpoint.Id);
        Assert.Single(rows);
        Assert.Equal(WebhookEvents.LeadCreated, rows[0].Event);
    }

    // ---------------------------------------------------------------- the body and the dedup key

    [Fact]
    public async Task the_envelope_carries_the_documented_fields_in_camel_case()
    {
        await Subscribe(WebhookEvents.LeadCreated);
        NewLead();
        await _h.Db.SaveChangesAsync();

        var row = Assert.Single(_h.RawDeliveries());
        using var doc = JsonDocument.Parse(row.Payload);
        var root = doc.RootElement;

        Assert.Equal(row.Id.ToString(), root.GetProperty("id").GetString());
        Assert.Equal(WebhookEvents.LeadCreated, root.GetProperty("event").GetString());
        Assert.Equal(nameof(Lead), root.GetProperty("entityType").GetString());
        Assert.Equal(_h.AdminId.ToString(), root.GetProperty("actor").GetProperty("id").GetString());
        Assert.Equal("سرنخ آزمون", root.GetProperty("data").GetProperty("fullName").GetString());
        Assert.True(root.TryGetProperty("occurredAtUtc", out _));
    }

    [Fact]
    public async Task one_event_shared_by_two_endpoints_keeps_one_dedup_key_but_two_deliveries()
    {
        var first = await Subscribe(WebhookEvents.LeadCreated);
        var second = (await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://second.example.test/orbit",
            Events = [WebhookEvents.LeadCreated]
        })).Endpoint;

        NewLead();
        await _h.Db.SaveChangesAsync();

        var rows = _h.RawDeliveries();
        Assert.Equal(2, rows.Count);
        Assert.Equal(rows[0].DedupKey, rows[1].DedupKey);
        Assert.NotEqual(rows[0].Id, rows[1].Id);
        Assert.NotEqual(rows[0].EndpointId, rows[1].EndpointId);
        Assert.StartsWith(WebhookEvents.LeadCreated + ":Lead:", rows[0].DedupKey, StringComparison.Ordinal);
        Assert.Single(_h.RawDeliveries(first.Id));
        Assert.Single(_h.RawDeliveries(second.Id));
    }

    [Fact]
    public async Task two_different_records_produce_two_dedup_keys()
    {
        await Subscribe(WebhookEvents.LeadCreated);

        NewLead("سرنخ یک");
        await _h.Db.SaveChangesAsync();
        NewLead("سرنخ دو");
        await _h.Db.SaveChangesAsync();

        var keys = _h.RawDeliveries().Select(x => x.DedupKey).ToList();
        Assert.Equal(2, keys.Count);
        Assert.NotEqual(keys[0], keys[1]);
        Assert.All(keys, k => Assert.StartsWith(WebhookEvents.LeadCreated + ":Lead:", k, StringComparison.Ordinal));
    }

    [Fact]
    public async Task the_service_refuses_a_plain_http_or_loopback_url_and_keeps_the_crm_write()
    {
        await Assert.ThrowsAsync<Orbit.Application.Common.DomainRuleException>(() =>
            Hooks().CreateAsync(new UpsertWebhookEndpointRequest
            {
                Url = "http://hooks.example.test/orbit",
                Events = [WebhookEvents.LeadCreated]
            }));

        await Assert.ThrowsAsync<Orbit.Application.Common.DomainRuleException>(() =>
            Hooks().CreateAsync(new UpsertWebhookEndpointRequest
            {
                Url = "https://127.0.0.1:5000/orbit",
                Events = [WebhookEvents.LeadCreated]
            }));

        Assert.Empty(_h.RawDeliveries());
    }

    [Fact]
    public async Task unknown_event_names_are_dropped_and_an_empty_subscription_is_refused()
    {
        var created = await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://hooks.example.test/orbit",
            Events = [WebhookEvents.LeadCreated, "lead.deleted", "not.a.real.event"]
        });

        Assert.Equal([WebhookEvents.LeadCreated], created.Endpoint.Events);
        Assert.Matches("^[0-9a-f]{48}$", created.Secret);

        await Assert.ThrowsAsync<Orbit.Application.Common.DomainRuleException>(() =>
            Hooks().CreateAsync(new UpsertWebhookEndpointRequest
            {
                Url = "https://hooks.example.test/orbit",
                Events = ["nothing.useful"]
            }));
    }

    [Fact]
    public async Task the_list_never_carries_the_secret_but_create_and_rotate_do()
    {
        var created = await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://hooks.example.test/orbit",
            Events = [WebhookEvents.LeadCreated]
        });

        var rotated = await Hooks().RotateSecretAsync(created.Endpoint.Id);
        Assert.Matches("^[0-9a-f]{48}$", rotated.Secret);
        Assert.NotEqual(created.Secret, rotated.Secret);

        var row = Assert.Single(await Hooks().ListAsync());

        // Four characters from each end: enough to tell two keys apart, never enough to use one.
        Assert.Equal(9, row.SecretHint.Length);
        Assert.Equal(rotated.Secret[..4], row.SecretHint[..4]);
        Assert.Equal(rotated.Secret[^4..], row.SecretHint[^4..]);
        Assert.Contains("…", row.SecretHint);

        var wire = JsonSerializer.Serialize(await Hooks().ListAsync());
        Assert.DoesNotContain(created.Secret, wire);
        Assert.DoesNotContain(rotated.Secret, wire);
    }
}
