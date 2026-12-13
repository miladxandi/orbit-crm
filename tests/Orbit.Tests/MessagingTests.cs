using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Messaging;

namespace Orbit.Tests;

/// <summary>
/// Messaging through two providers that behave nothing alike: sms.ir answers a pull and never pushes, Resend
/// pushes and cannot be asked. The tests therefore follow a row all the way — composer, provider call, card —
/// with the network replaced by the harness fakes, because the point is what Orbit persisted and logged, not
/// whether a handset rang.
/// </summary>
public sealed class MessagingTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private const string Mobile = "09121234567";
    private const string NormalizedMobile = "989121234567";

    private static SendMessageRequest ToLead(Guid leadId, string body, MessageChannel channel = MessageChannel.Sms)
        => new() { Channel = channel, LeadId = leadId, Body = body, Subject = "موضوع آزمون" };

    private async Task<LeadDto> NewLeadAsync(string fullName, string? phone = Mobile, string? email = null)
        => await _h.Leads(_h.As("admin")).CreateAsync(new CreateLeadRequest
        {
            FullName = fullName,
            Type = AccountType.Individual,
            Phone = phone,
            Email = email,
            OwnerId = _h.RepId,
            EstimatedValue = 10_000_000m,
            CurrencyCode = "IRR"
        });

    /// <summary>Turns both channels on, which is also the only way a test reaches a ready provider.</summary>
    private static async Task EnableAsync(IMessagingService messaging)
        => await messaging.UpdateAsync(new UpdateMessagingSettingsRequest
        {
            SmsEnabled = true,
            SmsApiKey = "smsir-key-for-tests",
            SmsLineNumber = "02100000000",
            EmailEnabled = true,
            EmailApiKey = "re_key_for_tests",
            EmailFrom = "noreply@example.test",
            PublicBaseUrl = "https://orbit.test"
        });

    [Fact]
    public async Task Paragraphs_survive_the_trip_to_the_provider_untouched()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("نگین صدر");

        var body = "سلام نگین\n\nپیشنهاد ما برای شما فعال است.\n\nهزینه به‌روز شده و قابل پرداخت است.\n\nبا احترام، تیم اوربیت";
        var result = await rig.Service.SendAsync(ToLead(lead.Id, body));

        var sent = Assert.Single(result.Messages);
        Assert.Equal(MessageState.Submitted, sent.State);

        // The text sms.ir was handed is the text the operator wrote, blank lines included.
        Assert.Equal(body, rig.Sms.LastText);

        var stored = await _h.RawMessage(sent.Id);
        Assert.Equal(rig.Sms.LastText, stored.Body);
        Assert.Equal(4, MessageText.Paragraphs(stored.Body).Count);
    }

    [Fact]
    public async Task One_message_fills_every_card_of_the_person_it_reached()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("مریم رضایی", email: "maryam@example.test");

        var sent = Assert.Single((await rig.Service.SendAsync(ToLead(lead.Id, "سلام مریم"))).Messages);

        Assert.Equal(lead.Id, sent.LeadId);
        Assert.Equal(NormalizedMobile, sent.Recipient);
        Assert.Equal("مریم رضایی", sent.RecipientName);

        var stored = await _h.RawMessage(sent.Id);
        Assert.Equal(lead.OwnerId, stored.OwnerId);
        Assert.NotNull(stored.ActivityId);

        // Exactly one timeline entry, on the lead's own history.
        var activities = _h.RawActivities(a => a.LeadId == lead.Id && a.Type == ActivityType.Sms);
        Assert.Single(activities);
        Assert.Contains("مریم رضایی", activities[0].Title);
    }

    [Fact]
    public async Task Sms_delivery_arrives_from_a_poll_and_rewrites_the_same_card_entry()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("سارا کاظمی");

        var sent = Assert.Single((await rig.Service.SendAsync(ToLead(lead.Id, "سلام سارا"))).Messages);
        Assert.False(sent.IsFinal);
        Assert.NotNull(sent.ProviderMessageId);

        // Nothing is invented on the way: until the operator reports, the row stays where the send left it.
        Assert.Equal(MessageState.Submitted, (await _h.RawMessage(sent.Id)).State);

        rig.Sms.Report(NormalizedMobile, deliveryState: 1, cost: 4_500m);
        var detail = await rig.Service.RefreshStatusAsync(sent.Id);

        Assert.Equal(MessageState.Delivered, detail.Message.State);
        Assert.Equal("تحویل شد", detail.Message.StateLabel);
        Assert.NotNull(detail.Message.DeliveredAtUtc);
        Assert.Contains(detail.Events, e => e.Source == MessageEventSource.SmsStatus);
        Assert.Equal(4_500m, detail.Message.Cost);

        // The card grows one line that changes wording, rather than a line per provider report.
        var card = _h.RawActivities(a => a.LeadId == lead.Id && a.Type == ActivityType.Sms);
        Assert.Single(card);
        Assert.Contains("تحویل شد", card[0].Title);
    }

    [Fact]
    public async Task Bulk_send_gives_every_recipient_their_own_row_and_skips_the_addressless()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);

        var first = await NewLeadAsync("آیدا محمدی", phone: "09121110001");
        var second = await NewLeadAsync("بهروز نیک", phone: "09121110002");
        var third = await NewLeadAsync("پیمان کریمی", phone: null);

        var result = await rig.Service.SendBulkAsync(new SendBulkMessageRequest
        {
            Channel = MessageChannel.Sms,
            Body = "همایش روز پنج‌شنبه",
            LeadIds = [first.Id, second.Id, third.Id]
        });

        Assert.Equal(2, result.Messages.Count);
        var rejected = Assert.Single(result.Rejected);
        Assert.Contains("پیمان کریمی", rejected);

        // One provider call for the pack, but the rows stay separate so each card can be read alone.
        var pack = Assert.Single(rig.Sms.Packs);
        Assert.Equal(2, pack.Mobiles.Count);
        Assert.Contains("989121110001", pack.Mobiles);
        Assert.Contains("989121110002", pack.Mobiles);

        Assert.Equal(first.Id, result.Messages.Single(m => m.LeadId == first.Id).LeadId);
        Assert.Equal(second.Id, result.Messages.Single(m => m.LeadId == second.Id).LeadId);
    }

    [Fact]
    public async Task Email_carries_the_html_the_operator_typed_next_to_plain_text()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("هدیه احمدی", phone: null, email: "hedyeh@example.test");

        var result = await rig.Service.SendAsync(new SendMessageRequest
        {
            Channel = MessageChannel.Email,
            LeadId = lead.Id,
            Subject = "گزارش ماهانه",
            Body = "سلام هدیه\n\nگزارش پیوست است.",
            Html = "<p>سلام <strong>هدیه</strong></p><p>گزارش پیوست است.</p>"
        });

        var sent = Assert.Single(result.Messages);
        var (text, html) = rig.Email.LastBody;

        Assert.Equal("سلام هدیه\n\nگزارش پیوست است.", text);
        Assert.NotNull(html);
        Assert.Contains("<strong>هدیه</strong>", html);

        var stored = await _h.RawMessage(sent.Id);
        Assert.Equal(html, stored.Html);
        Assert.Equal("گزارش ماهانه", stored.Subject);
    }

    [Fact]
    public async Task Script_in_the_html_field_never_reaches_the_mailbox()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("کاوه رستمی", phone: null, email: "kaveh@example.test");

        await rig.Service.SendAsync(new SendMessageRequest
        {
            Channel = MessageChannel.Email,
            LeadId = lead.Id,
            Subject = "تبریک",
            Body = "سلام کاوه",
            Html = "<p>سلام</p><script>alert('x')</script>"
        });

        var (_, html) = rig.Email.LastBody;
        Assert.NotNull(html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alert('x')", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Email_status_needs_a_signed_webhook_and_a_replay_is_dropped()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("نیلوفر صالح", phone: null, email: "niloofar@example.test");

        var sent = Assert.Single((await rig.Service.SendAsync(new SendMessageRequest
        {
            Channel = MessageChannel.Email,
            LeadId = lead.Id,
            Subject = "یادآوری",
            Body = "سلام نیلوفر"
        })).Messages);

        var providerId = rig.Email.Sends[0].Id;

        var first = await rig.Ingestor.IngestEmailAsync(new EmailWebhookEnvelope(
            $$"""{"type":"email.delivered","email_id":"{{providerId}}"}""",
            SvixId: "msg_1", SvixTimestamp: "1700000000", SvixSignature: "v1=test", RemoteIp: "127.0.0.1"));

        Assert.True(first.Accepted);
        Assert.Equal(MessageState.Delivered, first.State);
        Assert.Equal(sent.Id, first.MessageId);

        var replay = await rig.Ingestor.IngestEmailAsync(new EmailWebhookEnvelope(
            $$"""{"type":"email.delivered","email_id":"{{providerId}}"}""",
            SvixId: "msg_1", SvixTimestamp: "1700000000", SvixSignature: "v1=test", RemoteIp: "127.0.0.1"));

        Assert.True(replay.Duplicate);
        Assert.Equal(1, _h.RawMessageEvents(sent.Id).Count(e => e.EventName == "delivered"));

        // A push that does not verify must change nothing at all, not even a note.
        rig.Email.SignatureOk = false;
        var forged = await rig.Ingestor.IngestEmailAsync(new EmailWebhookEnvelope(
            $$"""{"type":"email.bounced","email_id":"{{providerId}}"}""",
            SvixId: "msg_2", SvixTimestamp: "1700000001", SvixSignature: "v1=bad", RemoteIp: "127.0.0.1"));

        Assert.False(forged.Accepted);
        Assert.Equal(MessageState.Delivered, (await _h.RawMessage(sent.Id)).State);
        Assert.DoesNotContain(_h.RawMessageEvents(sent.Id), e => e.EventName == "bounced");
    }

    [Fact]
    public async Task Scheduled_sms_can_be_withdrawn_from_the_provider_queue()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);
        var lead = await NewLeadAsync("رضا میری");

        var release = DateTime.UtcNow.AddHours(6);
        var sent = Assert.Single((await rig.Service.SendAsync(new SendMessageRequest
        {
            LeadId = lead.Id,
            Body = "یادآور جلسه",
            ScheduledAtUtc = release
        })).Messages);

        Assert.Equal(MessageState.Scheduled, sent.State);
        Assert.NotNull(sent.ScheduledAtUtc);

        var pack = Assert.Single(rig.Sms.Packs);
        Assert.NotNull(pack.SendAtUtc);
        Assert.True(pack.SendAtUtc > DateTime.UnixEpoch);

        var cancelled = await rig.Service.CancelAsync(sent.Id);
        var packId = (await _h.RawMessage(sent.Id)).ProviderBatchId;

        Assert.Equal(MessageState.Cancelled, cancelled.State);
        Assert.Equal("لغو شد", cancelled.StateLabel);
        Assert.Contains(rig.Sms.DeletedPacks, id => id == packId);
    }

    [Fact]
    public async Task Both_keys_are_write_only_and_an_untouched_channel_keeps_its_settings()
    {
        var admin = _h.As("admin");
        var rig = _h.Messaging(admin);
        var status = await rig.Service.UpdateAsync(new UpdateMessagingSettingsRequest
        {
            SmsEnabled = true,
            SmsApiKey = "first-sms-key-1234",
            SmsLineNumber = "02100000000",
            EmailEnabled = true,
            EmailApiKey = "re_key_first_test",
            EmailFrom = "first@example.test"
        });

        Assert.True(status.HasSmsApiKey);
        Assert.DoesNotContain("first-sms-key-1234", status.SmsApiKeyHint ?? "");
        Assert.DoesNotContain("re_key_first_test", status.EmailApiKeyHint ?? "");

        // Saving the SMS half alone — echoing the email half back without a key — must not unconfigure email.
        var again = await _h.Messaging(_h.As("admin")).Service.UpdateAsync(new UpdateMessagingSettingsRequest
        {
            SmsEnabled = true,
            SmsApiKey = "second-sms-key-5678",
            SmsLineNumber = "02100000000",
            EmailEnabled = true,
            EmailFrom = "first@example.test"
        });

        Assert.True(again.HasSmsApiKey);
        Assert.True(again.HasEmailApiKey);
        Assert.Equal("first@example.test", again.EmailFrom);

        var stored = await _h.Db.MessagingSettings.AsNoTracking().SingleAsync();
        Assert.Equal("first@example.test", stored.EmailFrom);
    }

    [Fact]
    public async Task A_representative_may_read_history_without_being_allowed_to_send()
    {
        await EnableAsync(_h.Messaging(_h.As("admin")).Service);
        var lead = await NewLeadAsync("شیدا نوروزی");

        var viewer = CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative, Permissions.MessagesView);
        var messaging = _h.Messaging(viewer);

        var refused = await Assert.ThrowsAsync<ForbiddenException>(
            () => messaging.Service.SendAsync(ToLead(lead.Id, "سلام شیدا")));
        Assert.Contains(Permissions.MessagesSend, refused.Message);

        // Reading is allowed and simply has nothing to show yet.
        Assert.Empty((await messaging.Service.ListAsync(new MessageFilters())).Items);
    }

    [Fact]
    public async Task A_message_is_refused_when_no_channel_is_configured()
    {
        var rig = _h.Messaging(_h.As("admin"));
        var lead = await NewLeadAsync("امین شریفی");

        var error = await Assert.ThrowsAsync<DomainRuleException>(
            () => rig.Service.SendAsync(ToLead(lead.Id, "سلام امین")));

        Assert.Contains("فعال نیست", error.Message);
        Assert.Empty(rig.Sms.Packs);
        Assert.Equal(0, await _h.Db.OutboundMessages.CountAsync());
    }

    /// <summary>
    /// The same number entering one campaign twice is charged once — and the second row is named, because a
    /// name that disappears from a hundred-row list without a word is a name nobody can account for later.
    /// </summary>
    [Fact]
    public async Task A_repeated_address_is_sent_once_and_the_operator_is_told()
    {
        var rig = _h.Messaging(_h.As("admin"));
        await EnableAsync(rig.Service);

        var first = await NewLeadAsync("فرهاد اسدی", phone: "09122223333");
        var again = await NewLeadAsync("فرهاد اسدی", phone: "09122223333");

        var result = await rig.Service.SendBulkAsync(new SendBulkMessageRequest
        {
            Channel = MessageChannel.Sms,
            Body = "پیگیری پیشنهاد",
            LeadIds = [first.Id, again.Id]
        });

        var message = Assert.Single(result.Messages);
        Assert.Equal("989122223333", message.Recipient);

        var warning = Assert.Single(result.Rejected);
        Assert.Contains("تکراری", warning);

        // The pack really carries one number: two entries would be two messages billed to the same handset.
        var pack = Assert.Single(rig.Sms.Packs);
        Assert.Single(pack.Mobiles);
    }

    /// <summary>
    /// A server already deployed for Telefonchy knows its own public host, so the email tab must reuse that
    /// rather than wait for a second variable nobody thinks to set.
    /// </summary>
    [Fact]
    public async Task The_webhook_host_comes_from_the_deployment_when_the_screen_has_none()
    {
        var rig = _h.Messaging(_h.As("admin"), publicBaseUrl: null,
            integrationsBaseUrl: "https://crm.example.com");

        var status = await rig.Service.UpdateAsync(new UpdateMessagingSettingsRequest
        {
            EmailEnabled = true,
            EmailApiKey = "re_key_for_tests",
            EmailFrom = "noreply@example.test"
        });

        Assert.Equal("https://crm.example.com/api/messaging/resend/webhook", status.EmailWebhookUrl);
        Assert.True(status.HasEmailWebhookSecret);
        Assert.Null(status.LastError);
    }

    /// <summary>
    /// Without any host there is nothing to register, yet the rest of the screen still saves: an operator who
    /// came only to fix the SMS line must not be blocked by a receiver they did not ask for.
    /// </summary>
    [Fact]
    public async Task A_missing_public_host_is_reported_instead_of_failing_the_save()
    {
        var rig = _h.Messaging(_h.As("admin"), publicBaseUrl: null);

        var status = await rig.Service.UpdateAsync(new UpdateMessagingSettingsRequest
        {
            SmsEnabled = true,
            SmsApiKey = "smsir-key-for-tests",
            SmsLineNumber = "02100000000",
            EmailEnabled = true,
            EmailApiKey = "re_key_for_tests",
            EmailFrom = "noreply@example.test"
        });

        Assert.True(status.SmsEnabled);
        Assert.True(status.EmailEnabled);
        Assert.Null(status.EmailWebhookId);
        Assert.Contains("نشانی عمومی", status.LastError);
        Assert.Empty(rig.Email.DeletedWebhooks);
    }
}
