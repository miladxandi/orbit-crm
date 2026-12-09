using System.Security.Cryptography;
using System.Text;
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
/// The delivery half of outbound webhooks, proven over a sender the test controls: what gets posted, how a refusal
/// is retried, when a row stops, and what the signature covers. No listening port is involved.
/// </summary>
public sealed class WebhookDeliveryTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private IWebhookService Hooks(IWebhookSender? sender = null, bool allowInsecure = false)
        => _h.Webhooks(_h.As("admin"), sender, allowInsecure);

    /// <summary>Records every request and answers with whatever the test told the receiver to do.</summary>
    private sealed class Receiver(Func<int, WebhookSendResult> answer) : IWebhookSender
    {
        public List<WebhookRequest> Calls { get; } = [];

        public Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken ct = default)
        {
            Calls.Add(request);
            return Task.FromResult(answer(Calls.Count));
        }
    }

    private static WebhookSendResult Accepted() => WebhookSendResult.Ok(202);

    private static Receiver AlwaysRefusing() => new(_ => WebhookSendResult.Fail(500, "گیرنده رد کرد."));

    /// <summary>The endpoint the service last put in the change tracker, so a test can bend its configuration.</summary>
    private WebhookEndpoint Target(Guid id)
        => _h.Db.WebhookEndpoints.Local.FirstOrDefault(x => x.Id == id)
           ?? _h.Db.WebhookEndpoints.AsNoTracking().Single(x => x.Id == id);

    private async Task<(WebhookEndpointDto Endpoint, WebhookDelivery Row)> QueuedLeadAsync(
        string url = "https://hooks.example.test/orbit", string name = "سرنخ آزمون")
    {
        var endpoint = (await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = url,
            Events = [WebhookEvents.LeadCreated]
        })).Endpoint;

        _h.Db.Leads.Add(new Lead { FullName = name, OwnerId = _h.AdminId, City = "تهران" });
        await _h.Db.SaveChangesAsync();

        return (endpoint, Assert.Single(_h.RawDeliveries(endpoint.Id)));
    }

    // ---------------------------------------------------------------- the happy path

    [Fact]
    public async Task a_delivery_is_posted_exactly_as_it_was_queued()
    {
        var (endpoint, queued) = await QueuedLeadAsync();
        var receiver = new Receiver(_ => Accepted());

        Assert.Equal(1, await _h.Dispatch(receiver).RunOnceAsync());

        var call = Assert.Single(receiver.Calls);
        Assert.Equal(queued.Id, call.DeliveryId);
        Assert.Equal(endpoint.Url, call.Url);
        Assert.Equal(WebhookEvents.LeadCreated, call.EventName);
        Assert.Equal(queued.DedupKey, call.DedupKey);
        Assert.Equal(queued.Payload, call.Payload);

        var row = _h.RawDeliveries(endpoint.Id).Single();
        Assert.Equal(WebhookDeliveryStatus.Sent, row.Status);
        Assert.Equal(202, row.ResponseCode);
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.SentAtUtc);
        Assert.Null(row.LastError);
    }

    [Fact]
    public async Task the_signature_is_hmac_sha256_over_the_exact_bytes_posted()
    {
        // RFC 4231 test case 1, so the format is pinned to the standard rather than to this implementation.
        var known = WebhookSigner.Compute("Jefe", Encoding.UTF8.GetBytes("what do ya want for nothing?"));
        Assert.Equal("sha256=5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", known);

        var (endpoint, row) = await QueuedLeadAsync();
        var secret = (await Hooks().RotateSecretAsync(endpoint.Id)).Secret;
        var target = Target(endpoint.Id);
        Assert.Equal(secret, target.Secret);

        var expected = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(row.Payload))).ToLowerInvariant();

        Assert.Equal(expected, WebhookDispatch.SignatureOf(target, row));
        Assert.NotEqual(expected, WebhookSigner.Compute(secret, Encoding.UTF8.GetBytes(row.Payload + " ")));
    }

    [Fact]
    public async Task one_pass_drains_at_most_25_rows_and_the_rest_wait_for_the_next_tick()
    {
        var endpoint = (await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://hooks.example.test/orbit",
            Events = [WebhookEvents.LeadCreated]
        })).Endpoint;

        for (var i = 0; i < 30; i++)
            _h.Db.Leads.Add(new Lead { FullName = $"سرنخ {i}", OwnerId = _h.AdminId, City = "تهران" });
        await _h.Db.SaveChangesAsync();

        Assert.Equal(30, _h.RawDeliveries(endpoint.Id).Count);

        var receiver = new Receiver(_ => Accepted());
        Assert.Equal(WebhookDispatch.BatchSize, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Equal(WebhookDispatch.BatchSize, receiver.Calls.Count);

        var statuses = _h.RawDeliveries(endpoint.Id).Select(x => x.Status).ToList();
        Assert.Equal(WebhookDispatch.BatchSize, statuses.Count(x => x == WebhookDeliveryStatus.Sent));
        Assert.Equal(30 - WebhookDispatch.BatchSize, statuses.Count(x => x == WebhookDeliveryStatus.Pending));
    }

    // ---------------------------------------------------------------- retries

    [Fact]
    public async Task a_refused_delivery_waits_the_documented_backoff_between_attempts()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var receiver = AlwaysRefusing();
        var dispatch = _h.Dispatch(receiver);
        var row = _h.Db.WebhookDeliveries.Single(x => x.EndpointId == endpoint.Id);
        var target = Target(endpoint.Id);

        for (var attempt = 1; attempt <= WebhookDispatch.Backoff.Count; attempt++)
        {
            var before = DateTime.UtcNow;
            Assert.False(await dispatch.AttemptAsync(row, target, before));
            Assert.Equal(WebhookDeliveryStatus.Failed, row.Status);
            Assert.Equal(attempt, row.Attempts);
            Assert.Equal(500, row.ResponseCode);

            var wait = row.NextAttemptAtUtc - before;
            Assert.InRange(wait, WebhookDispatch.Backoff[attempt - 1] - TimeSpan.FromSeconds(5),
                WebhookDispatch.Backoff[attempt - 1] + TimeSpan.FromSeconds(5));
        }

        Assert.Equal(4, receiver.Calls.Count);
        Assert.All(receiver.Calls, c => Assert.Equal(row.Payload, c.Payload));
    }

    [Fact]
    public async Task the_fifth_failure_dead_letters_the_row_and_it_is_never_picked_up_again()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var dispatch = _h.Dispatch(AlwaysRefusing());
        var row = _h.Db.WebhookDeliveries.Single(x => x.EndpointId == endpoint.Id);
        var target = Target(endpoint.Id);

        for (var attempt = 0; attempt < WebhookDispatch.MaxAttempts; attempt++)
            Assert.False(await dispatch.AttemptAsync(row, target, DateTime.UtcNow));

        Assert.Equal(WebhookDeliveryStatus.Dead, row.Status);
        Assert.Equal(WebhookDispatch.MaxAttempts, row.Attempts);
        Assert.NotNull(row.LastError);
        await _h.Db.SaveChangesAsync();

        var later = new Receiver(_ => Accepted());
        Assert.Equal(0, await _h.Dispatch(later).RunOnceAsync());
        Assert.Empty(later.Calls);
        Assert.Equal(WebhookDeliveryStatus.Dead, _h.RawDeliveries(endpoint.Id).Single().Status);
    }

    [Fact]
    public async Task a_row_is_left_alone_until_its_next_attempt()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var row = _h.Db.WebhookDeliveries.Single(x => x.EndpointId == endpoint.Id);
        row.Status = WebhookDeliveryStatus.Failed;
        row.NextAttemptAtUtc = DateTime.UtcNow.AddHours(2);
        await _h.Db.SaveChangesAsync();

        var receiver = new Receiver(_ => Accepted());
        Assert.Equal(0, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Empty(receiver.Calls);
    }

    [Fact]
    public async Task a_receiver_that_never_answers_keeps_its_own_error_line()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var row = _h.Db.WebhookDeliveries.Single(x => x.EndpointId == endpoint.Id);

        Assert.False(await _h.Dispatch(new CrmHarness.RefusingSender())
            .AttemptAsync(row, Target(endpoint.Id), DateTime.UtcNow));

        Assert.Equal("ارسال نشد.", row.LastError);
        Assert.Null(row.ResponseCode);
        Assert.Equal(WebhookDeliveryStatus.Failed, row.Status);
    }

    // ---------------------------------------------------------------- configuration mistakes stop the row

    [Fact]
    public async Task a_deleted_endpoint_dead_letters_its_queued_rows_without_a_send()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var target = Target(endpoint.Id);
        target.IsDeleted = true;
        target.DeletedAtUtc = DateTime.UtcNow;
        await _h.Db.SaveChangesAsync();

        var receiver = new Receiver(_ => Accepted());
        Assert.Equal(0, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Empty(receiver.Calls);

        var row = _h.RawDeliveries(endpoint.Id).Single();
        Assert.Equal(WebhookDeliveryStatus.Dead, row.Status);
        Assert.Equal(0, row.Attempts);
    }

    [Fact]
    public async Task an_endpoint_switched_off_after_queueing_refuses_without_a_send()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        await Hooks().UpdateAsync(endpoint.Id, new UpsertWebhookEndpointRequest
        {
            Url = endpoint.Url,
            Events = [WebhookEvents.LeadCreated],
            IsActive = false
        });

        var receiver = new Receiver(_ => Accepted());
        Assert.Equal(0, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Empty(receiver.Calls);

        var row = _h.RawDeliveries(endpoint.Id).Single();
        Assert.Equal(WebhookDeliveryStatus.Dead, row.Status);
        Assert.Contains("غیرفعال", row.LastError);
    }

    [Fact]
    public async Task an_event_removed_from_the_subscription_refuses_the_queued_row()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        await Hooks().UpdateAsync(endpoint.Id, new UpsertWebhookEndpointRequest
        {
            Url = endpoint.Url,
            Events = [WebhookEvents.DealWon],
            IsActive = true
        });

        var receiver = new Receiver(_ => Accepted());
        Assert.Equal(0, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Empty(receiver.Calls);

        var row = _h.RawDeliveries(endpoint.Id).Single();
        Assert.Equal(WebhookDeliveryStatus.Dead, row.Status);
        Assert.Contains("اشتراک", row.LastError);
    }

    [Fact]
    public async Task an_illegal_url_is_refused_before_the_socket_opens()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var target = Target(endpoint.Id);
        target.Url = "https://127.0.0.1:5000/orbit";
        await _h.Db.SaveChangesAsync();

        var receiver = new Receiver(_ => Accepted());
        Assert.Equal(0, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Empty(receiver.Calls);
        Assert.Equal(WebhookDeliveryStatus.Dead, _h.RawDeliveries(endpoint.Id).Single().Status);

        // The guard is re-checked on every send, and an operator who says this box posts to itself gets it.
        Assert.False(WebhookGuard.IsAllowed(target.Url, false, out _));
        Assert.True(WebhookGuard.IsAllowed(target.Url, true, out _));
    }

    [Fact]
    public async Task nothing_is_sent_while_the_integration_is_disabled()
    {
        var (endpoint, _) = await QueuedLeadAsync();
        var receiver = new Receiver(_ => Accepted());

        Assert.False(_h.Dispatch(receiver, enabled: false).Enabled);
        Assert.Equal(0, await _h.Dispatch(receiver, enabled: false).RunOnceAsync());
        Assert.Empty(receiver.Calls);

        var queued = _h.RawDeliveries(endpoint.Id).Single();
        Assert.Equal(WebhookDeliveryStatus.Pending, queued.Status);
        Assert.Equal(0, queued.Attempts);

        // Re-enabling drains what piled up while the switch was off.
        Assert.Equal(1, await _h.Dispatch(receiver).RunOnceAsync());
        Assert.Equal(WebhookDeliveryStatus.Sent, _h.RawDeliveries(endpoint.Id).Single().Status);
    }

    // ---------------------------------------------------------------- the test button and resend

    [Fact]
    public async Task the_test_button_pings_an_endpoint_and_reports_the_live_answer()
    {
        var endpoint = (await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://hooks.example.test/orbit",
            Events = [WebhookEvents.LeadCreated]
        })).Endpoint;

        var receiver = new Receiver(_ => Accepted());
        var delivered = await Hooks(receiver).TestAsync(endpoint.Id);

        Assert.Equal(WebhookEvents.Ping, delivered.Event);
        Assert.Equal(WebhookDeliveryStatus.Sent, delivered.Status);
        Assert.Equal(202, delivered.ResponseCode);

        // ping is not in the subscription list, and it still goes out.
        Assert.DoesNotContain(WebhookEvents.Ping, endpoint.Events);
        using var doc = JsonDocument.Parse(delivered.Payload);
        Assert.Equal(WebhookEvents.Ping, doc.RootElement.GetProperty("event").GetString());
        Assert.Equal(endpoint.Id.ToString(),
            doc.RootElement.GetProperty("data").GetProperty("endpointId").GetString());

        // The failure answer reaches the page too, rather than showing a green tick.
        var failed = await Hooks(new Receiver(_ => WebhookSendResult.Fail(503, "در دسترس نبود.")))
            .TestAsync(endpoint.Id);
        Assert.Equal(WebhookDeliveryStatus.Failed, failed.Status);
        Assert.Equal(503, failed.ResponseCode);
        Assert.NotNull(failed.LastError);
    }

    [Fact]
    public async Task resending_replays_the_stored_body_byte_for_byte()
    {
        var (endpoint, queued) = await QueuedLeadAsync();
        var dispatch = _h.Dispatch(AlwaysRefusing());
        var row = _h.Db.WebhookDeliveries.Single(x => x.EndpointId == endpoint.Id);

        for (var attempt = 0; attempt < WebhookDispatch.MaxAttempts; attempt++)
            await dispatch.AttemptAsync(row, Target(endpoint.Id), DateTime.UtcNow);
        await _h.Db.SaveChangesAsync();
        Assert.Equal(WebhookDeliveryStatus.Dead, row.Status);

        var back = new Receiver(_ => Accepted());
        var dto = await Hooks(back).ResendAsync(row.Id);

        Assert.Equal(WebhookDeliveryStatus.Sent, dto.Status);
        Assert.Equal(1, dto.Attempts);
        Assert.Null(dto.LastError);

        var call = Assert.Single(back.Calls);
        Assert.Equal(queued.Payload, call.Payload);
        Assert.Equal(queued.DedupKey, call.DedupKey);
    }

    [Fact]
    public async Task the_delivery_log_reads_newest_first_and_is_limited()
    {
        var endpoint = (await Hooks().CreateAsync(new UpsertWebhookEndpointRequest
        {
            Url = "https://hooks.example.test/orbit",
            Events = [WebhookEvents.LeadCreated]
        })).Endpoint;

        for (var i = 0; i < 4; i++)
        {
            _h.Db.Leads.Add(new Lead { FullName = $"سرنخ {i}", OwnerId = _h.AdminId, City = "تهران" });
            await _h.Db.SaveChangesAsync();
        }

        var page = await Hooks().DeliveriesAsync(endpoint.Id, take: 3);
        Assert.Equal(3, page.Count);
        Assert.All(page, x => Assert.Equal(WebhookEvents.LeadCreated, x.Event));
        Assert.True(page[0].CreatedAtUtc >= page[^1].CreatedAtUtc);
        Assert.All(page, x => Assert.Contains("\"event\"", x.Payload));

        await Assert.ThrowsAsync<Orbit.Application.Common.NotFoundException>(
            () => Hooks().DeliveriesAsync(Guid.NewGuid()));
    }
}
