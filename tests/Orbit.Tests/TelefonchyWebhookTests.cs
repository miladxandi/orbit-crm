using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Services;

namespace Orbit.Tests;

/// <summary>
/// The inbound side of the Telefonchy integration: what a delivered webhook turns into, and what the pull
/// worker stores. Telefonchy documents no retry policy and signs nothing, so the rules under test are the
/// ones that keep a repeated or out-of-order delivery from inventing or duplicating a call.
/// </summary>
public sealed class TelefonchyWebhookTests : IAsyncLifetime
{
    private const string Caller = "09123456789";

    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private TelefonchyWriter Writer() => new(_h.Db, new TelefonchyMatcher(_h.Db));

    private TelefonchyIngestor Ingestor() => new(_h.Db, Writer());

    /// <summary>The row every test starts from: a default owner, since the provider sends anonymous callers.</summary>
    private async Task<TelefonchySettings> SettingsAsync(Guid? defaultOwner = null)
    {
        var settings = await Writer().SettingsAsync(CancellationToken.None);
        settings.DefaultOwnerId ??= defaultOwner ?? _h.ManagerId;
        await _h.Db.SaveChangesAsync(CancellationToken.None);
        return settings;
    }

    private async Task<Guid> ContactAsync(string mobile, Guid ownerId)
        => (await _h.Contacts(_h.As("admin")).CreateAsync(new CreateContactRequest
        {
            FirstName = "نگین",
            LastName = "کارگر",
            Mobile = mobile,
            OwnerId = ownerId,
        })).Id;

    private async Task LinkExtensionAsync(string number, Guid userId)
    {
        _h.Db.TelefonchyExtensions.Add(new TelefonchyExtension
        {
            ServiceId = "srv-1",
            Number = number,
            UserId = userId,
            RefreshedAtUtc = DateTime.UtcNow,
        });

        await _h.Db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<TelefonchyCall> RowAsync(string cuid)
        => await _h.Db.TelefonchyCalls.AsNoTracking().SingleAsync(c => c.Cuid == cuid, CancellationToken.None);

    /// <summary>Settings as the pull worker needs them: a token and a service, but analysis left at its default.</summary>
    private async Task<TelefonchySettings> ConnectedAsync(bool autoAnalysis = true)
    {
        var settings = await SettingsAsync();
        settings.Token = "test-token-0123456789";
        settings.ServiceId = "srv-1";
        settings.AutoAnalysis = autoAnalysis;
        await _h.Db.SaveChangesAsync(CancellationToken.None);
        return settings;
    }

    private TelefonchySync Sync(ITelefonchyGateway gateway)
        => new(_h.Db, new ConfigurationBuilder().Build(), gateway, Writer());

    private static StubGateway Gateway(params (string Path, string Json)[] routes) => new(routes);

    private static int CountOf(string? text, string needle)
    {
        if (text is null) return 0;
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // ------------------------------------------------------------------ CDR

    [Fact]
    public async Task A_cdr_webhook_creates_the_call_and_matches_the_contact()
    {
        await SettingsAsync();
        var contact = await ContactAsync(Caller, _h.RepId);

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-1"), "203.0.113.9");
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.False(result.Duplicate);
        Assert.Equal(TelefonchyEventState.Processed, result.State);
        Assert.Equal("cuid-1", result.Cuid);

        var row = await RowAsync("cuid-1");
        Assert.Equal(contact, row.ContactId);
        Assert.Equal(TelefonchyMatchState.MatchedByPhone, row.MatchState);
        Assert.Equal(_h.RepId, row.OwnerId);
        Assert.Equal(Caller, row.SourceNumber);
        Assert.Equal("incoming", row.DirectionRaw);
        Assert.Equal("ANSWERED", row.StatusRaw);
        Assert.Equal(5, row.WaitSeconds);
        Assert.Equal(124, row.TalkSeconds);
        Assert.Equal("98765", row.FileId);
        Assert.Equal(TelefonchyCallOrigin.Webhook, row.Origin);
        Assert.NotNull(row.MatchedAtUtc);

        var raw = await _h.Db.TelefonchyEvents.AsNoTracking().SingleAsync(e => e.Id == result.EventId,
            CancellationToken.None);
        Assert.Equal("203.0.113.9", raw.RemoteIp);
        Assert.Contains("\"call_source\"", raw.PayloadJson);

        // AutoLogCalls is on by default, and the minutes figure rounds up so a 2-minute call is not 0.
        var logged = await _h.Db.Calls.AsNoTracking().SingleAsync(CancellationToken.None);
        Assert.Equal(logged.Id, row.CallId);
        Assert.Equal(CallDirection.Inbound, logged.Direction);
        Assert.Equal(CallStatus.Completed, logged.Status);
        Assert.Equal(CallOutcome.Connected, logged.Outcome);
        Assert.Equal(3, logged.DurationMinutes);
        Assert.Equal(contact, logged.ContactId);
        Assert.Equal(_h.RepId, logged.OwnerId);
        Assert.Contains("Cuid: cuid-1", logged.Notes);
        Assert.Contains("تماس ورودی از", logged.Purpose);
    }

    [Fact]
    public async Task A_cdr_jalali_timestamp_becomes_the_right_instant()
    {
        await SettingsAsync();
        await ContactAsync(Caller, _h.RepId);

        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-jalali"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await RowAsync("cuid-jalali");
        Assert.NotNull(row.RingAtUtc);

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
        var wall = TimeZoneInfo.ConvertTimeFromUtc(row.RingAtUtc!.Value, zone);
        var jalali = new PersianCalendar();

        Assert.Equal((1404, 9, 14, 10, 35, 16), (jalali.GetYear(wall), jalali.GetMonth(wall),
            jalali.GetDayOfMonth(wall), wall.Hour, wall.Minute, wall.Second));

        // The answer time is the ring plus the queue wait, and the CDR's own end time wins over arithmetic.
        Assert.Equal(row.RingAtUtc!.Value.AddSeconds(5), row.StartedAtUtc);
        Assert.Equal(174, (int)(row.EndedAtUtc!.Value - row.StartedAtUtc!.Value).TotalSeconds);
    }

    [Fact]
    public async Task A_redelivered_cdr_changes_nothing_the_second_time()
    {
        await SettingsAsync();
        await ContactAsync(Caller, _h.RepId);
        var payload = Cdr(cuid: "cuid-dup");

        var first = await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, payload, null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);
        var second = await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, payload, null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.True(second.Duplicate);
        Assert.Equal(first.EventId, second.EventId);
        Assert.Equal(first.CallRowId, second.CallRowId);

        Assert.Equal(1, await _h.Db.TelefonchyEvents.CountAsync(CancellationToken.None));
        Assert.Single(_h.Db.TelefonchyCalls.AsNoTracking());
        Assert.Equal(1, await _h.Db.Calls.CountAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_no_answer_status_is_not_counted_as_answered()
    {
        await SettingsAsync();
        await ContactAsync(Caller, _h.RepId);

        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr,
            Cdr(cuid: "cuid-missed", status: "NO ANSWER", talk: 0), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await RowAsync("cuid-missed");
        Assert.False(row.IsAnswered);

        var logged = await _h.Db.Calls.AsNoTracking().SingleAsync(CancellationToken.None);
        Assert.Equal(CallStatus.Missed, logged.Status);
        Assert.Equal(CallOutcome.NoAnswer, logged.Outcome);
        Assert.Equal(0, logged.DurationMinutes);
    }

    [Fact]
    public async Task An_unmatched_call_stays_out_of_the_crm_timeline()
    {
        await SettingsAsync();

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.Cdr,
            Cdr(cuid: "cuid-unknown", source: "09990001122"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await RowAsync("cuid-unknown");
        Assert.Equal(_h.ManagerId, row.OwnerId);
        Assert.Equal(TelefonchyMatchState.Unmatched, row.MatchState);
        Assert.Null(row.ContactId);
        Assert.Null(row.CallId);
        Assert.Empty(_h.Db.Calls.AsNoTracking());
        Assert.Contains("09990001122", result.Detail);
    }

    [Fact]
    public async Task An_extension_owner_wins_over_the_default_owner()
    {
        await SettingsAsync(defaultOwner: _h.ManagerId);
        await LinkExtensionAsync("101", _h.RepId);

        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr,
            Cdr(cuid: "cuid-exten", source: "09990003344", exten: "101"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await RowAsync("cuid-exten");
        Assert.Equal(_h.RepId, row.OwnerId);
        Assert.Equal(TelefonchyMatchState.MatchedByExtension, row.MatchState);
    }

    [Fact]
    public async Task A_masked_caller_number_is_stored_but_never_matched()
    {
        await SettingsAsync();
        await ContactAsync(Caller, _h.RepId);

        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-masked", source: "09*****5674"),
            null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await RowAsync("cuid-masked");
        Assert.Equal("09*****5674", row.SourceNumber);
        Assert.Equal(TelefonchyMatchState.Unmatched, row.MatchState);
        Assert.Null(row.ContactId);
    }

    // ------------------------------------------------------------------ events

    [Fact]
    public async Task Ringing_and_hangup_events_fill_one_call_row()
    {
        await SettingsAsync();

        var rang = await Ingestor().IngestAsync(TelefonchyEventKind.CallEvent,
            Event("cuid-evt", "ringing", "2026-12-05 08:30:00"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var hung = await Ingestor().IngestAsync(TelefonchyEventKind.CallEvent,
            Event("cuid-evt", "hangup", "2026-12-05 08:30:41"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(rang.CallRowId, hung.CallRowId);
        Assert.Single(_h.Db.TelefonchyCalls.AsNoTracking());
        Assert.Equal(2, await _h.Db.TelefonchyEvents.CountAsync(CancellationToken.None));

        var row = await RowAsync("cuid-evt");
        Assert.NotNull(row.RingAtUtc);
        Assert.NotNull(row.EndedAtUtc);
        Assert.True(row.EndedAtUtc > row.RingAtUtc);
        Assert.Equal(TelefonchyCallOrigin.Event, row.Origin);
    }

    [Fact]
    public async Task A_cdr_outranks_the_row_a_ring_event_started()
    {
        await SettingsAsync();
        await ContactAsync(Caller, _h.RepId);

        await Ingestor().IngestAsync(TelefonchyEventKind.CallEvent, Event("cuid-upgrade", "ringing"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr,
            Cdr(cuid: "cuid-upgrade", rowId: "48123"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await RowAsync("cuid-upgrade");
        Assert.Equal(TelefonchyCallOrigin.Webhook, row.Origin);
        Assert.Equal("48123", row.RowId);
        Assert.Equal(124, row.TalkSeconds);
        Assert.Single(_h.Db.TelefonchyCalls.AsNoTracking());
    }

    [Fact]
    public async Task An_unreadable_webhook_is_archived_instead_of_applied()
    {
        await SettingsAsync();

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.Unknown,
            """{"something":"else"}""", null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(TelefonchyEventKind.Unknown, result.Kind);
        Assert.Equal(TelefonchyEventState.Ignored, result.State);
        Assert.Null(result.CallRowId);
        Assert.Empty(_h.Db.TelefonchyCalls.AsNoTracking());

        var stored = await _h.Db.TelefonchyEvents.AsNoTracking().SingleAsync(e => e.Id == result.EventId,
            CancellationToken.None);
        Assert.Contains("هم‌خوان نبود", stored.Error);

        // The body is kept even when it is unusable: it is the only evidence of what was pushed.
        Assert.Contains("something", stored.PayloadJson);
    }

    [Fact]
    public async Task A_body_that_does_not_fit_its_route_is_marked_failed()
    {
        var settings = await SettingsAsync();

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.CallEvent,
            """{"something":"else"}""", null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(TelefonchyEventKind.CallEvent, result.Kind);
        Assert.Equal(TelefonchyEventState.Failed, result.State);
        Assert.Contains("cuid", result.Detail);
        Assert.Contains("cuid", settings.LastError);

        // A failed webhook still tells the screen something arrived, so LastWebhookAtUtc moves.
        Assert.NotNull(settings.LastWebhookAtUtc);
    }

    [Fact]
    public async Task A_call_nobody_maps_to_falls_back_to_an_administrator()
    {
        var settings = await Writer().SettingsAsync(CancellationToken.None);
        settings.DefaultOwnerId = null;

        // With no extension, no CRM record and no configured default, the row still needs an owner for
        // data scope to work, so the seeded administrator takes it rather than the webhook being dropped.
        await _h.Db.SaveChangesAsync(CancellationToken.None);
        Assert.NotNull(settings.WebhookSecret);

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.Cdr,
            Cdr(cuid: "cuid-ownerless", source: "09990005566", exten: "999"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(TelefonchyEventState.Processed, result.State);
        Assert.Equal(_h.AdminId, (await RowAsync("cuid-ownerless")).OwnerId);
    }

    // ------------------------------------------------------------------ IVR

    [Fact]
    public async Task Ivr_input_keeps_its_leading_zero_and_links_the_call()
    {
        await SettingsAsync();

        await Ingestor().IngestAsync(TelefonchyEventKind.CallEvent, Event("cuid-ivr", "ringing"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.IvrInput,
            """{"unique_id":"cuid-ivr","src":"09120000000","dst":"101","data":"03"}""", null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(TelefonchyEventKind.IvrInput, result.Kind);
        Assert.Equal(TelefonchyEventState.Processed, result.State);
        Assert.Equal("cuid-ivr", result.Cuid);

        var stored = await _h.Db.TelefonchyEvents.AsNoTracking().SingleAsync(e => e.Id == result.EventId,
            CancellationToken.None);
        Assert.Equal("03", stored.IvrDigits);
        Assert.NotNull(stored.CallRowId);
        Assert.Contains("ورودی منو: 03", result.Detail);
    }

    [Fact]
    public async Task Empty_ivr_digits_fail_the_webhook_rather_than_standing_for_no_input()
    {
        await SettingsAsync();

        var result = await Ingestor().IngestAsync(TelefonchyEventKind.IvrInput,
            """{"unique_id":"cuid-empty","data":""}""", null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(TelefonchyEventState.Failed, result.State);
        Assert.Contains("ورودی تلفن گویا خالی است", result.Detail);
    }

    // ------------------------------------------------------------------ pull

    [Fact]
    public async Task A_pulled_row_and_a_later_cdr_share_one_call()
    {
        var settings = await SettingsAsync();
        settings.Token = "test-token-0123456789";
        settings.ServiceId = "srv-1";
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var gateway = new StubGateway(("calls", """
            {"calls":[{"unique_id":"cuid-pull","call_id":"48200","type":"outgoing",
              "status":"ANSWERED","call_dest":"09990007788","exten":"102",
              "created_at":"2026-12-05 09:00:00","ended_at":"2026-12-05 09:02:30",
              "time_wait":0,"time_talk":150,"file_record":"a150.mp3"}],"paginator":{"next":null}}
            """));

        var sync = new TelefonchySync(_h.Db, new ConfigurationBuilder().Build(), gateway, Writer());
        var first = await sync.PullCallsAsync(CancellationToken.None);

        Assert.Equal(1, first.Fetched);
        Assert.Equal(1, first.Created);
        Assert.Equal(0, first.Updated);
        Assert.Null(first.Error);

        var pulled = await RowAsync("cuid-pull");
        Assert.Equal("48200", pulled.RowId);
        Assert.Equal(TelefonchyCallOrigin.Api, pulled.Origin);
        Assert.Equal("a150.mp3", pulled.FileName);
        Assert.Equal(150, pulled.TalkSeconds);

        var again = await sync.PullCallsAsync(CancellationToken.None);
        Assert.Equal(1, again.Fetched);
        Assert.Equal(0, again.Created);
        Assert.Equal(1, again.Updated);
        Assert.Single(_h.Db.TelefonchyCalls.AsNoTracking());

        var webhook = await Ingestor().IngestAsync(TelefonchyEventKind.Cdr,
            Cdr(cuid: "cuid-pull", rowId: "48200"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(pulled.Id, webhook.CallRowId);
        Assert.Equal(TelefonchyCallOrigin.Webhook, (await RowAsync("cuid-pull")).Origin);
        Assert.Single(_h.Db.TelefonchyCalls.AsNoTracking());
    }

    [Fact]
    public async Task A_directory_pull_keeps_the_extension_mapping_orbit_created()
    {
        var settings = await SettingsAsync();
        settings.Token = "test-token-0123456789";
        settings.ServiceId = "srv-1";
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        await LinkExtensionAsync("101", _h.RepId);

        var gateway = new StubGateway(
            ("services", """
                {"services":[{"service_id":"srv-1","trunks":[{"number":"02112345678","id":"t1",
                  "credit":{"value":"420000","expired_at":"1405-01-01"}}],
                  "extens":[{"number":"101","name":"فروش"}]}]}
                """),
            ("operators/status", """{"operators":[]}"""));

        var result = await new TelefonchySync(_h.Db, new ConfigurationBuilder().Build(), gateway, Writer())
            .PullDirectoryAsync(CancellationToken.None);

        Assert.Equal(2, result.Fetched);
        Assert.Equal(1, result.Created);
        Assert.Equal(1, result.Updated);

        var line = Assert.Single(_h.Db.TelefonchyLines.AsNoTracking());
        Assert.Equal("02112345678", line.Number);
        Assert.Equal(420000, line.CreditValue);
        Assert.Equal("t1", line.TrunkId);

        var exten = Assert.Single(_h.Db.TelefonchyExtensions.AsNoTracking());
        Assert.Equal("101", exten.Number);
        Assert.Equal("فروش", exten.Name);
        Assert.Equal(_h.RepId, exten.UserId);
    }

    // ---------------------------------------------------------------- reconciliation

    /// <summary>
    /// The case the customer card would otherwise miss: the call arrives while Orbit has no such number, and the
    /// customer is typed in days later — by which time the pull window has moved past that call for good.
    /// </summary>
    [Fact]
    public async Task A_call_pulled_before_the_number_existed_reaches_the_card_later()
    {
        await ConnectedAsync(autoAnalysis: false);

        await Sync(Gateway(("calls", """
            {"calls":[{"unique_id":"cuid-late","call_id":"48300","type":"outgoing",
              "status":"ANSWERED","call_dest":"09990007788","exten":"102",
              "created_at":"2026-12-01 09:00:00","ended_at":"2026-12-01 09:01:40",
              "time_wait":0,"time_talk":100}],"paginator":{"next":null}}
            """))).PullCallsAsync(CancellationToken.None);

        var stranger = await RowAsync("cuid-late");
        Assert.Null(stranger.CallId);
        Assert.Equal(TelefonchyMatchState.Unmatched, stranger.MatchState);

        var accountId = (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت آریا", Phone = "09990007788", OwnerId = _h.ManagerId
        })).Id;

        // The provider has nothing new to say; only the local records changed.
        var later = await Sync(Gateway(("calls", """{"calls":[],"paginator":{"next":null}}""")))
            .PullCallsAsync(CancellationToken.None);

        Assert.Equal(1, later.Backfilled);
        Assert.Equal(0, later.Fetched);

        var row = await RowAsync("cuid-late");
        Assert.NotNull(row.CallId);
        Assert.Equal(accountId, row.AccountId);

        var call = await _h.Db.Calls.AsNoTracking().SingleAsync(c => c.Id == row.CallId, CancellationToken.None);
        Assert.Equal(accountId, call.AccountId);
        Assert.Equal(CallDirection.Outbound, call.Direction);
        Assert.Equal(CallStatus.Completed, call.Status);

        // A third pass has nothing left to do: the row is linked and never doubled.
        Assert.Equal(0, (await Sync(Gateway(("calls", """{"calls":[],"paginator":{"next":null}}""")))
            .PullCallsAsync(CancellationToken.None)).Backfilled);
        Assert.Single(_h.Db.Calls.AsNoTracking().Where(c => c.Id == row.CallId));
    }

    /// <summary>
    /// A call matched to a person who is not filed under a customer yet still gets logged; linking that person to
    /// the company afterwards has to pull the old call onto the company card, timeline included.
    /// </summary>
    [Fact]
    public async Task A_call_on_a_contact_reaches_the_customer_when_the_contact_is_linked()
    {
        await ConnectedAsync(autoAnalysis: false);
        var contactId = await ContactAsync(Caller, _h.ManagerId);

        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-person", source: Caller), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var logged = await RowAsync("cuid-person");
        Assert.NotNull(logged.CallId);
        Assert.Null(logged.AccountId);

        var accountId = (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "گروه رها", OwnerId = _h.ManagerId
        })).Id;

        await _h.Relationships(_h.As("admin")).CreateAsync(new UpsertRelationshipRequest
        {
            ContactId = contactId, AccountId = accountId, JobTitle = "مدیر خرید"
        });

        var later = await Sync(Gateway(("calls", """{"calls":[],"paginator":{"next":null}}""")))
            .PullCallsAsync(CancellationToken.None);
        Assert.Equal(1, later.Backfilled);

        var call = await _h.Db.Calls.AsNoTracking().SingleAsync(c => c.Id == logged.CallId, CancellationToken.None);
        Assert.Equal(accountId, call.AccountId);
        Assert.Equal(contactId, call.ContactId);

        Assert.Contains(_h.RawActivities(a => a.CallId == call.Id), a => a.AccountId == accountId);
    }

    /// <summary>Turning automatic CRM logging off is honoured by the reconciliation pass too.</summary>
    [Fact]
    public async Task Reconciliation_leaves_rows_alone_when_auto_logging_is_off()
    {
        var settings = await ConnectedAsync(autoAnalysis: false);
        settings.AutoLogCalls = false;
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        await Sync(Gateway(("calls", """
            {"calls":[{"unique_id":"cuid-off","call_id":"48310","type":"incoming",
              "status":"ANSWERED","call_source":"09990007788","exten":"102",
              "created_at":"2026-12-01 09:00:00","ended_at":"2026-12-01 09:01:00",
              "time_wait":0,"time_talk":60}],"paginator":{"next":null}}
            """))).PullCallsAsync(CancellationToken.None);

        await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت آریا", Phone = "09990007788", OwnerId = _h.ManagerId
        });

        var result = await Sync(Gateway(("calls", """{"calls":[],"paginator":{"next":null}}""")))
            .PullCallsAsync(CancellationToken.None);

        Assert.Equal(0, result.Backfilled);
        Assert.Null((await RowAsync("cuid-off")).CallId);
        Assert.Empty(_h.Db.Calls.AsNoTracking().Where(c => c.Purpose.Contains("09990007788")));
    }

    // ---------------------------------------------------------------- analysis

    /// <summary>
    /// The provider only produces a report when it is asked, so this pass is what makes a summary exist on a
    /// customer card at all. It asks about conversations, and it asks once: the shared 60 req/min token is the
    /// same one the polls and the recordings spend.
    /// </summary>
    [Fact]
    public async Task A_sync_pass_requests_analysis_for_long_calls_and_never_twice()
    {
        await ConnectedAsync();
        await ContactAsync(Caller, _h.RepId);
        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-long"), null);
        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-short", rowId: "48124", talk: 4),
            null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var gateway = Gateway(
            ("calls", """{"calls":[]}"""),
            ("calls/analysis/request", """{"analysis_status":"requesting"}"""));

        await Sync(gateway).PullCallsAsync(CancellationToken.None);

        var asked = await RowAsync("cuid-long");
        Assert.Equal(TelefonchyAnalysisState.Requested, asked.AnalysisState);
        Assert.NotNull(asked.AnalysisRequestedAtUtc);

        // A handful of seconds is a mis-dial, not a conversation.
        Assert.Equal(TelefonchyAnalysisState.None, (await RowAsync("cuid-short")).AnalysisState);

        await Sync(gateway).PullCallsAsync(CancellationToken.None);
        Assert.Equal(1, gateway.Posted.Count(p => p == "calls/analysis/request"));
    }

    /// <summary>Turning the switch off has to stop the requests, not merely hide them.</summary>
    [Fact]
    public async Task Auto_analysis_off_asks_the_provider_for_nothing()
    {
        await ConnectedAsync(autoAnalysis: false);
        await ContactAsync(Caller, _h.RepId);
        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-off"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var gateway = Gateway(("calls", """{"calls":[]}"""));
        await Sync(gateway).PullCallsAsync(CancellationToken.None);

        Assert.Empty(gateway.Posted);
        Assert.Equal(TelefonchyAnalysisState.None, (await RowAsync("cuid-off")).AnalysisState);
    }

    /// <summary>
    /// A finished report belongs where the work is read: the call's own note field and one note on the matched
    /// customer. A refresh rewrites that section instead of stacking a second copy of it.
    /// </summary>
    [Fact]
    public async Task A_finished_report_lands_on_the_call_once_and_on_the_customer_note()
    {
        await ConnectedAsync();
        var contact = await ContactAsync(Caller, _h.RepId);
        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-report"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await _h.Db.TelefonchyCalls.SingleAsync(c => c.Cuid == "cuid-report", CancellationToken.None);
        var callId = row.CallId!.Value;
        row.AnalysisState = TelefonchyAnalysisState.Requested;
        row.AnalysisRequestedAtUtc = DateTime.UtcNow.AddMinutes(-5);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var gateway = Gateway(
            ("calls", """{"calls":[]}"""),
            ("calls/analysis/show", """
                {"analysis_status":"completed","progress":100,
                 "summary":"مشتری نگران قیمت بود و نمونه خواست.","outcome":"نیاز به پیگیری",
                 "customer_sentiment":"منفی"}
                """));

        await Sync(gateway).PullCallsAsync(CancellationToken.None);

        var call = await _h.Db.Calls.AsNoTracking().SingleAsync(c => c.Id == callId, CancellationToken.None);
        Assert.Contains(TelefonchyWriter.AnalysisMarker, call.Notes);
        Assert.Contains("نگران قیمت بود", call.Notes);
        Assert.Contains("پیامد: نیاز به پیگیری", call.Notes);
        Assert.Contains("لحن: منفی", call.Notes);

        // Whatever the person typed before the report is still the first thing there.
        Assert.Contains("Cuid: cuid-report", call.Notes);
        Assert.True(call.Notes!.IndexOf("Cuid:", StringComparison.Ordinal) <
                    call.Notes.IndexOf(TelefonchyWriter.AnalysisMarker, StringComparison.Ordinal));

        var note = Assert.Single(_h.Db.Notes.AsNoTracking().Where(n => n.ContactId == contact));
        Assert.StartsWith("تحلیل تماس cuid-report", note.Body);
        Assert.Equal(_h.RepId, note.AuthorId);
        Assert.Equal(1, _h.Db.Activities.AsNoTracking()
            .Count(a => a.CallId == callId && a.Type == ActivityType.Note));

        // A revised report replaces the section, and the second write of the same text changes nothing.
        row.AnalysisSummary = "بعد از پیگیری، نمونه ارسال شد.";
        await Writer().ApplyAnalysisToCallAsync(row, DateTime.UtcNow, CancellationToken.None);
        await Writer().ApplyAnalysisToCallAsync(row, DateTime.UtcNow, CancellationToken.None);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var again = await _h.Db.Calls.AsNoTracking().SingleAsync(c => c.Id == callId, CancellationToken.None);
        Assert.Equal(1, CountOf(again.Notes, TelefonchyWriter.AnalysisMarker));
        Assert.Contains("نمونه ارسال شد", again.Notes);
        Assert.DoesNotContain("نگران قیمت بود", again.Notes);

        var refreshed = Assert.Single(_h.Db.Notes.AsNoTracking().Where(n => n.ContactId == contact));
        Assert.Equal(1, CountOf(refreshed.Body, "تحلیل تماس cuid-report"));
        Assert.Contains("نمونه ارسال شد", refreshed.Body);
    }

    /// <summary>
    /// The customer card reads the report through the call DTO, so the fields have to survive the service read
    /// for the representative who owns the call — without needing the Telefonchy permission.
    /// </summary>
    [Fact]
    public async Task The_call_dto_carries_the_report_to_its_owner()
    {
        await ConnectedAsync();
        await ContactAsync(Caller, _h.RepId);
        await Ingestor().IngestAsync(TelefonchyEventKind.Cdr, Cdr(cuid: "cuid-dto"), null);
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var row = await _h.Db.TelefonchyCalls.SingleAsync(c => c.Cuid == "cuid-dto", CancellationToken.None);
        row.AnalysisState = TelefonchyAnalysisState.Completed;
        row.AnalysisSummary = "درخواست بازدید داد.";
        row.AnalysisOutcome = "بازدید هماهنگ شد";
        row.AnalysisSentiment = "مثبت";
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var rep = _h.As("jamie.rivera");
        var dto = await _h.Calls(rep).GetAsync(row.CallId!.Value, CancellationToken.None);
        Assert.Equal(row.Id, dto.TelefonchyCallId);
        Assert.Equal(TelefonchyAnalysisState.Completed, dto.AnalysisState);
        Assert.Equal("درخواست بازدید داد.", dto.AnalysisSummary);
        Assert.Equal("بازدید هماهنگ شد", dto.AnalysisOutcome);
        Assert.Equal("مثبت", dto.AnalysisSentiment);

        var listed = Assert.Single((await _h.Calls(rep).ListAsync(new CallFilters(), CancellationToken.None)).Items,
            item => item.Id == row.CallId);
        Assert.Equal(TelefonchyAnalysisState.Completed, listed.AnalysisState);
        Assert.Equal("درخواست بازدید داد.", listed.AnalysisSummary);

        // A call with no report of its own says so, rather than showing an empty analysis card.
        var plain = await _h.Calls(rep).ListAsync(new CallFilters { ContactId = Guid.NewGuid() },
            CancellationToken.None);
        Assert.Empty(plain.Items);
    }

    // ------------------------------------------------------------------ server clock

    /// <summary>
    /// The route answers each calendar as an object (<c>full</c> plus nested date and time parts). Flattening
    /// that into the card is what showed JSON on screen, so the object resolves to its printable text here.
    /// </summary>
    [Fact]
    public async Task The_service_clock_answers_both_calendars_as_printable_text()
    {
        var settings = await SettingsAsync();
        settings.Token = "test-token-0123456789";
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var gateway = new StubGateway(("current/date", """
            {"unix":1765101948,
             "jalali":{"full":"1405-09-16 13:25:48",
               "date":{"string":"1405-09-16","day":16,"month":9,"year":1405},
               "time":{"string":"13:25:48","hour":13,"min":25,"sec":48}},
             "gregorian":{"full":"2026-12-07 13:25:48",
               "date":{"string":"2026-12-07","day":7,"month":12,"year":2026},
               "time":{"string":"13:25:48","hour":13,"min":25,"sec":48}}}
            """));

        var writer = Writer();
        var service = new TelefonchyService(_h.Db, _h.As("admin"), new ConfigurationBuilder().Build(), gateway,
            writer, new TelefonchySync(_h.Db, new ConfigurationBuilder().Build(), gateway, writer));

        var time = await service.ServerTimeAsync(CancellationToken.None);

        Assert.Equal(1765101948, time.Unix);
        Assert.Equal("1405-09-16 13:25:48", time.Persian);
        Assert.Equal("2026-12-07 13:25:48", time.Gregorian);

        // The UI card joins these two with " · ", so neither may be a JSON transcript of the provider object.
        Assert.DoesNotContain("{", time.Persian);
        Assert.DoesNotContain("{", time.Gregorian);
    }

    [Fact]
    public async Task A_provider_object_reads_as_its_scalar_and_a_digit_list_stays_raw()
    {
        using var doc = JsonDocument.Parse("""
            {"jalali":{"full":"1405-09-16 13:25:48","date":{"string":"1405-09-16","day":16}},
             "digits":[1,0,1],"code":"200","flag":false}
            """);
        var root = doc.RootElement;

        Assert.Equal("1405-09-16 13:25:48", TelefonchyGateway.AsString(TelefonchyGateway.Child(root, "jalali")!.Value));
        Assert.Equal("200", TelefonchyGateway.AsString(TelefonchyGateway.Child(root, "code")!.Value));
        Assert.Equal("false", TelefonchyGateway.AsString(TelefonchyGateway.Child(root, "flag")!.Value));

        // The IVR ingest compares a digit list against menu codes, so "03" must not become the number three.
        Assert.Equal("[1,0,1]", TelefonchyGateway.AsString(TelefonchyGateway.Child(root, "digits")!.Value));

        // An object with no printable field is absent, not something to dump.
        using var opaque = JsonDocument.Parse("""{"only":{"day":16,"month":9}}""");
        Assert.Null(TelefonchyGateway.AsString(opaque.RootElement.GetProperty("only")));
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ payloads

    private static string Cdr(string cuid, string? rowId = "48123", string source = Caller,
        string status = "ANSWERED", int talk = 124, string exten = "101")
        => $$"""
           {"route":"cdr","data":{"call_id":"{{rowId}}","cuid":"{{cuid}}","service_id":"srv-1",
            "type":"incoming","status":"{{status}}","call_source":"{{source}}","call_dest":"02112345678",
            "exten":"{{exten}}","exten_name":"فروش","created_at":"1404-09-14 10:35:16",
            "ended_at":"1404-09-14 10:38:15","time_wait":"5","time_talk":"{{talk}}",
            "file_id":"98765","record_id":"4321","note":"تماس پشتیبانی"
           }
           }
           """;

    private static string Event(string cuid, string name, string? datetime = null)
    {
        var when = datetime is null ? "" : ",\"datetime\":\"" + datetime + "\"";

        return $$"""
            {"cuid":"{{cuid}}","event":"{{name}}","type":"incoming","src":"{{Caller}}","dest":"101",
             "service_id":"srv-1"{{when}}
            }
            """;
    }

    /// <summary>Stands in for the provider: routes are answered from the recorded JSON, nothing else.</summary>
    private sealed class StubGateway(params (string Path, string Json)[] routes) : ITelefonchyGateway
    {
        /// <summary>Every path the worker posted to, in order, so a pass can be shown to ask only once.</summary>
        public List<string> Posted { get; } = [];

        public Task<JsonElement> GetAsync(TelefonchyCredentials cred, string path,
            IReadOnlyList<(string Name, string Value)>? query, CancellationToken ct)
        {
            var match = routes.FirstOrDefault(r => r.Path == path);
            return match.Json is null
                ? throw new InvalidOperationException($"مسیر پیش‌بینی‌نشده: {path}")
                : Task.FromResult(JsonDocument.Parse(match.Json).RootElement.Clone());
        }

        public Task<JsonElement> PostAsync(TelefonchyCredentials cred, string path, object? body,
            CancellationToken ct)
        {
            Posted.Add(path);
            var match = routes.FirstOrDefault(r => r.Path == path);
            return match.Json is null
                ? throw new InvalidOperationException($"مسیر پیش‌بینی‌نشده: {path}")
                : Task.FromResult(JsonDocument.Parse(match.Json).RootElement.Clone());
        }

        public Task<TelefonchyFile> GetFileAsync(TelefonchyCredentials cred, string path,
            IReadOnlyList<(string Name, string Value)>? query, long maxBytes, CancellationToken ct)
            => throw new NotSupportedException(path);

        public Task<TelefonchyProbe> ProbeAsync(TelefonchyCredentials cred, CancellationToken ct)
            => Task.FromResult(new TelefonchyProbe(true, 200, 1, "ok", null));
    }
}
