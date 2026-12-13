using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Messaging;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// SMS through sms.ir and email through Resend, addressed from anywhere in the CRM.
/// </summary>
/// <remarks>
/// Three rules run through the whole class.
/// <para>
/// A message belongs to a person, not to a screen: it is filed under the lead, the customer and the contact
/// it reached, so the history is there whichever card an operator opens.
/// </para>
/// <para>
/// Paragraphs are content. The text is normalized once, on the way in, and stored as it will be sent — the
/// provider is never shown a version that differs from the version the card shows.
/// </para>
/// <para>
/// Nothing about delivery is inferred. A row moves only when the provider said something, which is why an SMS
/// is polled (<see cref="SmsStatusPoll"/>) and an email is waited for (<see cref="MessagingIngestor"/>).
/// </para>
/// </remarks>
public class MessagingService(OrbitDbContext db, ICurrentUser currentUser, MessagingStore store,
    MessageDispatch dispatch, SmsStatusPoll poll, ISmsIrGateway sms, IResendGateway email, IConfiguration config)
    : ServiceBase(db, currentUser), IMessagingService
{
    /// <summary>Composing is capped at a hundred rows a batch, the same ceiling the provider puts on a pack.</summary>
    public const int MaxRecipientsPerSend = MessagingSettings.SmsRecipientsPerPack;

    private const int SmsHardLimit = 3000;
    private const int EmailBodyLimit = 200_000;

    public const string WebhookRoute = "/api/messaging/resend/webhook";

    // ---------------------------------------------------------------- settings

    public async Task<MessagingStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        return Map(await store.SettingsAsync(ct));
    }

    public async Task<MessagingStatusDto> UpdateAsync(UpdateMessagingSettingsRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var settings = await store.SettingsAsync(ct);
        var now = DateTime.UtcNow;

        settings.SmsEnabled = request.SmsEnabled;
        settings.SmsBaseUrl = RequireValue(request.SmsBaseUrl, "آدرس سرویس پیامک");
        settings.SmsLineNumber = MessagingStore.Trim(request.SmsLineNumber, 32);
        settings.EmailEnabled = request.EmailEnabled;
        settings.EmailBaseUrl = RequireValue(request.EmailBaseUrl, "آدرس سرویس ایمیل");
        settings.EmailFrom = MessagingStore.Trim(request.EmailFrom, 200);
        settings.EmailReplyTo = MessagingStore.Trim(request.EmailReplyTo, 200);
        settings.PublicBaseUrl = MessagingStore.Trim(request.PublicBaseUrl, 500);

        // A blank field means «leave the stored key alone», the same convention as every other credential in
        // settings: the screen never receives the old value, so it can only ever send a new one or nothing.
        if (LooksLikeNewSecret(request.SmsApiKey)) settings.SmsApiKey = request.SmsApiKey!.Trim();
        if (LooksLikeNewSecret(request.EmailApiKey)) settings.EmailApiKey = request.EmailApiKey!.Trim();

        settings.UpdatedAtUtc = now;

        if (request.SyncEmailWebhook)
        {
            if (!MessagingStore.EmailReady(settings))
                throw new DomainRuleException("برای ساخت وب‌هوک ایمیل، کلید API و آدرس فرستنده لازم است.");

            await SyncWebhookAsync(settings, ct);
        }
        else if (settings.EmailEnabled && string.IsNullOrWhiteSpace(settings.EmailWebhookId))
        {
            // Enabling email should register its own receiver, but a registration that fails must not make the
            // whole screen unsavable — the operator may have come only to fix the SMS line. The reason is
            // already written to LastError, and the email tab is the place that shows it.
            try
            {
                await SyncWebhookAsync(settings, ct);
            }
            catch (DomainRuleException ex)
            {
                settings.LastError = MessagingStore.Trim(ex.Message, 1000) ?? settings.LastError;
            }
        }

        Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "تنظیمات ارسال پیام بروزرسانی شد", now,
            ActorId,
            body: $"پیامک: {(settings.SmsEnabled ? "فعال" : "غیرفعال")} · ایمیل: {(settings.EmailEnabled ? "فعال" : "غیرفعال")}",
            metadata: new { smsEnabled = settings.SmsEnabled, emailEnabled = settings.EmailEnabled }));

        await Db.SaveChangesAsync(ct);
        return Map(settings);
    }

    public async Task<MessagingAvailabilityDto> AvailabilityAsync(CancellationToken ct = default)
    {
        Require(Permissions.MessagesView);
        var settings = await store.SettingsAsync(ct);

        return new MessagingAvailabilityDto(MessagingStore.SmsReady(settings),
            MessagingStore.EmailReady(settings), settings.SmsLineNumber, settings.EmailFrom,
            MessagingStore.Notices(settings));
    }

    public async Task<MessagingTestResultDto> TestSmsAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var settings = await store.SettingsAsync(ct);

        if (!MessagingStore.SmsReady(settings))
            return new MessagingTestResultDto(false, "کلید API یا شماره خط پیامک کامل نشده است.", "config", [],
                null);

        try
        {
            var lines = await sms.GetLinesAsync(MessagingStore.SmsOf(settings), ct);
            var line = settings.SmsLineNumber;

            if (lines.Count == 0)
                return new MessagingTestResultDto(false, "این کلید هیچ فعالی ندارد.", "123", [], null);

            if (line is not null && !lines.Contains(line, StringComparer.Ordinal))
                return new MessagingTestResultDto(false,
                    $"کلید پیامک سالم است، اما خط {line} در فهرست خطوط آن نیست.", "101", lines, null);

            return new MessagingTestResultDto(true, $"اتصال پیامک برقرار است؛ {lines.Count} خط در دسترس.", null,
                lines, null);
        }
        catch (SmsIrApiException ex)
        {
            return new MessagingTestResultDto(false, ex.Message, ex.Status.ToString(), [], ex.Message);
        }
    }

    public async Task<MessagingTestResultDto> TestEmailAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var settings = await store.SettingsAsync(ct);

        if (!MessagingStore.EmailReady(settings))
            return new MessagingTestResultDto(false, "کلید API یا آدرس فرستنده ایمیل کامل نشده است.", "config", [],
                null);

        try
        {
            var domains = await email.GetDomainsAsync(MessagingStore.EmailOf(settings), ct);
            var sender = SenderAddress(settings.EmailFrom);

            var verified = sender is null
                ? domains.Count > 0
                : domains.Any(d => d.EndsWith(sender, StringComparison.OrdinalIgnoreCase));

            var notice = verified
                ? $"اتصال ایمیل برقرار است؛ {domains.Count} دامنه تاییدشده."
                : $"کلید ایمیل سالم است اما {settings.EmailFrom} روی دامنه‌ای که تایید شده فرستنده نیست.";

            return new MessagingTestResultDto(verified, notice, null, domains, null);
        }
        catch (ResendApiException ex)
        {
            return new MessagingTestResultDto(false, ex.Message, ex.Name ?? ex.StatusCode.ToString(), [],
                ex.Message);
        }
    }

    public async Task<MessagingStatusDto> SyncEmailWebhookAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var settings = await store.SettingsAsync(ct);

        if (!MessagingStore.EmailReady(settings))
            throw new DomainRuleException("برای ساخت وب‌هوک ایمیل، کلید API و آدرس فرستنده لازم است.");

        await SyncWebhookAsync(settings, ct);
        await Db.SaveChangesAsync(ct);
        return Map(settings);
    }

    /// <summary>
    /// Registers the receiver and keeps the secret it mints. The secret exists only in this response, so a
    /// registration that is not stored is a receiver that can never be verified — hence no partial path: the
    /// id, the secret and the URL are written together or the settings say why they are empty.
    /// </summary>
    private async Task SyncWebhookAsync(MessagingSettings settings, CancellationToken ct)
    {
        var root = PublicRoot(settings);
        if (string.IsNullOrWhiteSpace(root))
            throw new DomainRuleException(
                "نشانی عمومی فضای کاری وارد نشده است؛ وب‌هوک ایمیل به آدرس اینترنتی سرور نیاز دارد.");

        var url = root.TrimEnd('/') + WebhookRoute;
        var cred = MessagingStore.EmailOf(settings);

        try
        {
            var created = await email.CreateWebhookAsync(cred, url, ResendEvents.Subscribed, "Orbit CRM", ct);

            settings.EmailWebhookId = created.Id;
            settings.EmailWebhookUrl = created.Url;
            if (!string.IsNullOrWhiteSpace(created.SigningSecret))
                settings.EmailWebhookSecret = created.SigningSecret;
            settings.LastError = null;

            if (string.IsNullOrWhiteSpace(settings.EmailWebhookSecret))
                settings.LastError = "وب‌هوک ساخته شد اما کلید امضا برگشت؛ یک بار دیگر بسازید.";
        }
        catch (ResendApiException ex)
        {
            settings.LastError = MessagingStore.Trim($"ساخت وب‌هوک ایمیل: {ex.Message}", 1000);
            throw new DomainRuleException(settings.LastError ?? "ساخت وب‌هوک ایمیل ناموفق بود.");
        }
    }

    // ---------------------------------------------------------------- compose

    public async Task<MessagePreviewDto> PreviewAsync(SendMessageRequest request, CancellationToken ct = default)
    {
        Require(Permissions.MessagesView);

        var settings = await store.SettingsAsync(ct);
        var body = MessageText.Normalize(request.Body);
        var analysis = MessageText.Analyze(body);
        var targets = await ResolveAsync([Target(request)], settings, request.Channel, ct);

        return new MessagePreviewDto(targets.Items.Count, analysis.CharacterCount,
            request.Channel == MessageChannel.Sms ? analysis.Segments : 0, body,
            Warning(request, settings, body, analysis));
    }

    public async Task<SendMessageResultDto> SendAsync(SendMessageRequest request, CancellationToken ct = default)
    {
        Require(Permissions.MessagesSend);

        var settings = await store.SettingsAsync(ct);
        var resolution = await ResolveAsync([Target(request)], settings, request.Channel, ct);

        if (resolution.Items.Count == 0)
            throw new DomainRuleException(resolution.Missing.FirstOrDefault() ?? "گیرنده‌ای برای این پیام پیدا نشد.");

        return await QueueAsync(settings, request.Channel, resolution, request.Subject, request.Body,
            request.Html, request.ScheduledAtUtc, ct);
    }

    public async Task<SendMessageResultDto> SendBulkAsync(SendBulkMessageRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.MessagesSend);

        var settings = await store.SettingsAsync(ct);

        var targets = new List<RecordTarget>();
        targets.AddRange(request.LeadIds.Distinct().Select(id => new RecordTarget(LeadId: id)));
        targets.AddRange(request.AccountIds.Distinct().Select(id => new RecordTarget(AccountId: id)));
        targets.AddRange(request.ContactIds.Distinct().Select(id => new RecordTarget(ContactId: id)));
        targets.AddRange(request.OpportunityIds.Distinct().Select(id => new RecordTarget(OpportunityId: id)));

        // Bare addresses are allowed, but never mixed with records: a campaign either belongs to the CRM or it
        // is a one-off list, and a row that is half of each is impossible to explain on a card later.
        if (targets.Count == 0 && request.Recipients.Count > 0)
            targets.AddRange(request.Recipients.Select(raw => new RecordTarget(Raw: raw)));

        if (targets.Count == 0) throw new DomainRuleException("گیرنده‌ای برای این پیام انتخاب نشده است.");
        if (targets.Count > MaxRecipientsPerSend)
            throw new DomainRuleException(
                $"هر ارسال حداکثر می‌تواند {MaxRecipientsPerSend} گیرنده داشته باشد؛ لطفاً چند دسته کنید.");

        return await QueueAsync(settings, request.Channel,
            await ResolveAsync(targets, settings, request.Channel, ct), request.Subject, request.Body,
            request.Html, request.ScheduledAtUtc, ct);
    }

    /// <summary>
    /// Persists the rows, puts a live entry on every card, and only then offers them to the provider. The
    /// order matters: a message that the provider never heard of must still be visible and explainable, and
    /// one that the operator can already see is a message a lost response cannot hide.
    /// </summary>
    /// <remarks>
    /// The whole <see cref="Resolution"/> comes in rather than just the sendable half, because a campaign that
    /// silently dropped the three people without a number is worse than one that says so.
    /// </remarks>
    private async Task<SendMessageResultDto> QueueAsync(MessagingSettings settings, MessageChannel channel,
        Resolution resolution, string? subject, string? body, string? html,
        DateTime? scheduledAtUtc, CancellationToken ct)
    {
        var targets = resolution.Items;

        if (targets.Count == 0)
            throw new DomainRuleException("هیچ‌یک از گیرنده‌های انتخابی نشانی قابل ارسال نداشت.");

        var (smsReady, emailReady) = (MessagingStore.SmsReady(settings), MessagingStore.EmailReady(settings));

        if (channel == MessageChannel.Sms && !smsReady)
            throw new DomainRuleException("ارسال پیامک فعال نیست؛ کلید API و شماره خط را در تنظیمات کامل کنید.");
        if (channel == MessageChannel.Email && !emailReady)
            throw new DomainRuleException("ارسال ایمیل فعال نیست؛ کلید API و آدرس فرستنده را در تنظیمات کامل کنید.");

        var text = MessageText.Normalize(body);
        if (string.IsNullOrWhiteSpace(text)) throw new DomainRuleException("متن پیام خالی است.");
        if (channel == MessageChannel.Sms && text.Length > SmsHardLimit)
            throw new DomainRuleException($"متن پیامک از {SmsHardLimit} نویسه بیشتر است.");

        var emailHtml = channel == MessageChannel.Email ? BuildEmailHtml(text, html) : null;
        if (channel == MessageChannel.Email && text.Length + (emailHtml?.Length ?? 0) > EmailBodyLimit)
            throw new DomainRuleException("حجم متن ایمیل از حد مجاز بیشتر است.");

        var scheduled = scheduledAtUtc is { } at && at > DateTime.UtcNow ? at : (DateTime?)null;

        // sms.ir refuses a pack outside this window, so the composer refuses it too: better the operator hears
        // it before a row exists than after one has already failed. An email is held locally instead, and
        // carries no ceiling beyond its own schedule.
        if (scheduled is { } when && channel == MessageChannel.Sms &&
            ((when - DateTime.UtcNow).TotalHours < 1 || when > DateTime.UtcNow.AddDays(365)))
            throw new DomainRuleException("زمان ارسال پیامک باید بین یک ساعت تا یک سال آینده باشد.");

        var batchId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var sender = channel == MessageChannel.Sms ? settings.SmsLineNumber : settings.EmailFrom;
        var rows = new List<OutboundMessage>(targets.Count);

        foreach (var target in targets)
        {
            var message = new OutboundMessage
            {
                BatchId = batchId,
                Channel = channel,
                State = MessageState.Queued,
                Recipient = target.Address,
                RecipientName = MessagingStore.Trim(target.Name, 200),
                Subject = channel == MessageChannel.Email
                    ? MessagingStore.Trim(subject, 300) ?? "(بدون موضوع)"
                    : MessagingStore.Trim(subject, 300),
                Body = text,
                Html = emailHtml,
                Sender = MessagingStore.Trim(sender, 200),
                ScheduledAtUtc = scheduled,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                NextAttemptAtUtc = now,
                OwnerId = target.OwnerId,
                CreatedById = ActorId,
                LeadId = target.LeadId,
                AccountId = target.AccountId,
                ContactId = target.ContactId,
                OpportunityId = target.OpportunityId
            };

            rows.Add(message);
            Db.OutboundMessages.Add(message);
            await store.SyncActivityAsync(message, now, ct);
        }

        await Db.SaveChangesAsync(ct);

        var submitted = await dispatch.SubmitBatchAsync(batchId, ct);
        await Db.SaveChangesAsync(ct);

        var mapped = await MapManyAsync(rows, ct);
        var cost = rows.Where(r => r.Cost is not null).Sum(r => r.Cost!.Value);

        return new SendMessageResultDto(batchId, mapped, [.. resolution.Missing], submitted,
            rows.Count(r => r.State == MessageState.Scheduled), cost == 0 ? null : cost);
    }

    /// <summary>
    /// The HTML part of an email. Typed markup that stays inside the allowed tag set is passed through as the
    /// operator wrote it; anything that looks like a script, a form or an inline event handler is discarded in
    /// favour of the escaped text version, because the message will be opened in a mailbox we do not control.
    /// </summary>
    private static string BuildEmailHtml(string text, string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return MessageText.WrapEmailHtml(MessageText.TextToHtml(text), text);

        if (!MessageText.LooksLikeHtml(typed) || !MessageText.IsSafeEmailHtml(typed))
            return MessageText.WrapEmailHtml(MessageText.TextToHtml(typed), text);

        return MessageText.WrapEmailHtml(typed, text);
    }

    // ---------------------------------------------------------------- read

    public async Task<PagedResult<OutboundMessageDto>> ListAsync(MessageFilters filters,
        CancellationToken ct = default)
    {
        Require(Permissions.MessagesView);

        var query = Scoped(Db.OutboundMessages.AsQueryable());
        query = Apply(query, filters);
        query = Search(query, filters.Q, m => m.Recipient, m => m.RecipientName, m => m.Subject, m => m.Body);

        var sorted = Sort(query, filters.Sort, filters.Dir, SortMap,
            Key<OutboundMessage, DateTime>(m => m.CreatedAtUtc));

        var page = await ToPagedAsync(sorted, filters, ct);
        return new PagedResult<OutboundMessageDto>(await MapManyAsync(page.Items, ct), page.Page, page.PageSize,
            page.TotalCount);
    }

    public async Task<MessageCountersDto> CountersAsync(MessageFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.MessagesView);

        var query = Apply(Scoped(Db.OutboundMessages.AsQueryable()), filters);

        var grouped = await query
            .GroupBy(m => m.State)
            .Select(g => new { State = g.Key, Count = g.Count(), Cost = g.Sum(m => m.Cost) })
            .ToListAsync(ct);

        int Pick(MessageState state) => grouped.Where(g => g.State == state).Sum(g => g.Count);
        var total = grouped.Sum(g => g.Count);
        var cost = grouped.Select(g => g.Cost).Sum();

        return new MessageCountersDto(total, Pick(MessageState.Queued),
            Pick(MessageState.Submitted) + Pick(MessageState.Pending) + Pick(MessageState.Scheduled),
            Pick(MessageState.Delivered) + Pick(MessageState.Opened), Pick(MessageState.Undeliverable),
            Pick(MessageState.Failed) + Pick(MessageState.Cancelled), cost == 0 ? null : cost);
    }

    public async Task<OutboundMessageDetailDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.MessagesView);

        var message = await Db.OutboundMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new NotFoundException("پیام", id);
        RequireVisible(message.OwnerId, "پیام", id);

        var events = await Db.OutboundMessageEvents.AsNoTracking()
            .Where(e => e.MessageId == id)
            .OrderByDescending(e => e.ReceivedAtUtc)
            .Take(MessagingStore.HistoryLimit)
            .ToListAsync(ct);

        var dto = (await MapManyAsync([message], ct))[0];
        return new OutboundMessageDetailDto(dto, message.Body, message.Html, events.Select(MapEvent).ToList());
    }

    public async Task<OutboundMessageDetailDto> RefreshStatusAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.MessagesView);

        var message = await Db.OutboundMessages.FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new NotFoundException("پیام", id);
        RequireVisible(message.OwnerId, "پیام", id);

        var settings = await store.SettingsAsync(ct);

        // An email has no status endpoint at all: the only thing a refresh can do is re-read what the signed
        // webhook already delivered, so saying so beats pretending the provider was asked.
        if (message.Channel == MessageChannel.Sms && !string.IsNullOrWhiteSpace(message.ProviderMessageId))
        {
            if (MessagingStore.SmsReady(settings)) await poll.RefreshAsync(message, settings, ct);
        }

        return await GetAsync(id, ct);
    }

    public async Task<OutboundMessageDto> CancelAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.MessagesSend);

        var message = await Db.OutboundMessages.FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new NotFoundException("پیام", id);
        RequireVisible(message.OwnerId, "پیام", id);

        var now = DateTime.UtcNow;

        if (MessageStates.IsFinal(message.State))
            throw new DomainRuleException("این پیام به نتیجه نهایی رسیده و قابل لغو نیست.");

        if (message.Channel == MessageChannel.Email && message.State != MessageState.Queued)
            throw new DomainRuleException("ایمیلی که به سرویس سپرده شده قابل بازگرداندن نیست.");

        if (message.Channel == MessageChannel.Sms && !string.IsNullOrWhiteSpace(message.ProviderBatchId))
        {
            var settings = await store.SettingsAsync(ct);
            try
            {
                var deleted = await sms.DeletePackAsync(MessagingStore.SmsOf(settings),
                    message.ProviderBatchId!, ct);

                store.AddNote(message, MessageEventSource.Manual, "pack.cancelled",
                    detail: $"{deleted.SmsCount} پیام از صف اپراتور حذف و {deleted.ReturnedCreditCount} اعتبار " +
                            "بازگشت.",
                    payload: message.ProviderBatchId);
            }
            catch (SmsIrApiException ex) when (ex.Status == 112)
            {
                store.AddNote(message, MessageEventSource.Manual, "pack.gone",
                    detail: "صف اپراتور این بسته را نداشت؛ احتمالاً پیش از لغو ارسال شده است.");
            }
        }
        else
        {
            store.AddNote(message, MessageEventSource.Manual, "queue.cancelled",
                detail: "پیام پیش از رسیدن به سرویس لغو شد.");
        }

        message.State = MessageState.Cancelled;
        message.UpdatedAtUtc = now;
        await store.SyncActivityAsync(message, now, ct);
        await Db.SaveChangesAsync(ct);

        return (await MapManyAsync([message], ct))[0];
    }

    // ---------------------------------------------------------------- plumbing

    private record RecordTarget(Guid? LeadId = null, Guid? AccountId = null, Guid? ContactId = null,
        Guid? OpportunityId = null, string? Raw = null);

    private record ResolvedTarget(string Address, string? Name, Guid OwnerId, Guid? LeadId, Guid? AccountId,
        Guid? ContactId, Guid? OpportunityId);

    /// <summary>Sendable targets, plus every reason a pointed-at recipient did not become one.</summary>
    private sealed record Resolution(List<ResolvedTarget> Items, List<string> Missing);

    /// <summary>
    /// A person read only to borrow an address from — the contact behind a lead, or a seat at a deal table.
    /// A record rather than a tuple because EF cannot project into a tuple literal.
    /// </summary>
    private sealed record LinkedContact(Guid Id, string Name, string? Mobile, string? Phone, string? Email);

    private static RecordTarget Target(SendMessageRequest r) => new(r.LeadId, r.AccountId, r.ContactId,
        r.OpportunityId, r.To);

    /// <summary>
    /// Turns what the operator pointed at into an address, a name and the cards this message must appear on.
    /// A record outside the caller's data scope answers as missing rather than forbidden, which is the same
    /// rule every other module uses when it is handed somebody else's id.
    /// </summary>
    private async Task<Resolution> ResolveAsync(IReadOnlyList<RecordTarget> targets,
        MessagingSettings settings, MessageChannel channel, CancellationToken ct)
    {
        var items = new List<ResolvedTarget>();
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // An address that repeats inside one campaign is sent once, but the operator is still told about it:
        // a name that vanishes from a hundred-row list without a word is a name nobody can account for later.
        bool Once(string address, string? who)
        {
            if (seen.Add(address)) return true;
            missing.Add($"«{who ?? address}» نشانی تکراری داشت و فقط یک بار ارسال می‌شود.");
            return false;
        }

        var leadIds = targets.Where(t => t.LeadId is not null).Select(t => t.LeadId!.Value).Distinct().ToList();
        var accountIds = targets.Where(t => t.AccountId is not null).Select(t => t.AccountId!.Value).Distinct()
            .ToList();
        var contactIds = targets.Where(t => t.ContactId is not null).Select(t => t.ContactId!.Value).Distinct()
            .ToList();
        var dealIds = targets.Where(t => t.OpportunityId is not null).Select(t => t.OpportunityId!.Value)
            .Distinct().ToList();

        var leads = leadIds.Count == 0
            ? []
            : await Scoped(Db.Leads.AsNoTracking()).Where(l => leadIds.Contains(l.Id))
                .Select(l => new { l.Id, l.FullName, l.Phone, l.Email, l.OwnerId, l.AccountId, l.ContactId,
                    l.ConvertedAccountId, l.ConvertedContactId })
                .ToListAsync(ct);

        var accounts = accountIds.Count == 0
            ? []
            : await Scoped(Db.Accounts.AsNoTracking()).Where(a => accountIds.Contains(a.Id))
                .Select(a => new { a.Id, a.Name, a.Phone, a.Email, a.OwnerId })
                .ToListAsync(ct);

        var contacts = contactIds.Count == 0
            ? []
            : await Scoped(Db.Contacts.AsNoTracking()).Where(c => contactIds.Contains(c.Id))
                .Select(c => new { c.Id, c.FullName, c.Mobile, c.Phone, c.Email, c.OwnerId })
                .ToListAsync(ct);

        var deals = dealIds.Count == 0
            ? []
            : await Scoped(Db.Opportunities.AsNoTracking()).Where(o => dealIds.Contains(o.Id))
                .Select(o => new { o.Id, o.Title, o.OwnerId, o.AccountId, o.LeadId })
                .ToListAsync(ct);

        // A deal carries no address of its own, so the people attached to it are read in one go.
        var dealContacts = dealIds.Count == 0
            ? []
            : await Db.OpportunityContacts.AsNoTracking()
                .Where(oc => dealIds.Contains(oc.OpportunityId))
                .Select(oc => new { oc.OpportunityId, oc.ContactId, oc.IsDecisionMaker })
                .ToListAsync(ct);

        var extraContactIds = dealContacts.Select(d => d.ContactId)
            .Concat(leads.SelectMany(l => new[] { l.ContactId, l.ConvertedContactId })
                .Where(id => id is not null).Select(id => id!.Value))
            .Where(id => !contactIds.Contains(id))
            .Distinct().ToList();

        List<LinkedContact> linked = extraContactIds.Count == 0
            ? []
            : await Db.Contacts.AsNoTracking().Where(c => extraContactIds.Contains(c.Id))
                .Select(c => new LinkedContact(c.Id, c.FullName, c.Mobile, c.Phone, c.Email))
                .ToListAsync(ct);

        var linkedById = linked.ToDictionary(l => l.Id);

        foreach (var target in targets)
        {
            if (target.Raw is not null)
            {
                var raw = Pick(channel, target.Raw, null, null);
                if (raw is null)
                {
                    missing.Add($"نشانی «{target.Raw}» معتبر نیست.");
                    continue;
                }

                if (Once(raw, null))
                    items.Add(new ResolvedTarget(raw, null, ActorId, null, null, null, null));
                continue;
            }

            if (target.LeadId is { } leadId)
            {
                var lead = leads.FirstOrDefault(l => l.Id == leadId);
                if (lead is null)
                {
                    missing.Add("سرنخ انتخابی در دسترس شما نیست.");
                    continue;
                }

                var contact = lead.ContactId is { } cid && linkedById.TryGetValue(cid, out var lc)
                    ? lc
                    : null;

                var address = Pick(channel, contact?.Mobile, contact?.Email,
                    channel == MessageChannel.Sms ? lead.Phone : lead.Email);

                if (address is null)
                {
                    missing.Add($"سرنخ «{lead.FullName}» نشانی مناسب این کانال ندارد.");
                    continue;
                }

                if (!Once(address, lead.FullName)) continue;

                items.Add(new ResolvedTarget(address, lead.FullName, lead.OwnerId, lead.Id,
                    lead.ConvertedAccountId ?? lead.AccountId, lead.ConvertedContactId ?? lead.ContactId, null));
                continue;
            }

            if (target.AccountId is { } accountId)
            {
                var account = accounts.FirstOrDefault(a => a.Id == accountId);
                if (account is null)
                {
                    missing.Add("مشتری انتخابی در دسترس شما نیست.");
                    continue;
                }

                var address = Pick(channel, account.Phone, account.Email, account.Phone);
                if (address is null)
                {
                    missing.Add($"مشتری «{account.Name}» نشانی مناسب این کانال ندارد.");
                    continue;
                }

                if (!Once(address, account.Name)) continue;
                items.Add(new ResolvedTarget(address, account.Name, account.OwnerId, null, account.Id, null,
                    null));
                continue;
            }

            if (target.ContactId is { } contactId)
            {
                var contact = contacts.FirstOrDefault(c => c.Id == contactId);
                if (contact is null)
                {
                    missing.Add("شخص انتخابی در دسترس شما نیست.");
                    continue;
                }

                var address = channel == MessageChannel.Sms
                    ? NormalizeFor(channel, contact.Mobile) ?? NormalizeFor(channel, contact.Phone)
                    : NormalizeFor(channel, contact.Email);

                if (address is null)
                {
                    missing.Add($"«{contact.FullName}» شماره همراه یا ایمیل ثبت‌شده ندارد.");
                    continue;
                }

                if (!Once(address, contact.FullName)) continue;
                items.Add(new ResolvedTarget(address, contact.FullName, contact.OwnerId, null, null, contact.Id,
                    null));
                continue;
            }

            if (target.OpportunityId is { } dealId)
            {
                var deal = deals.FirstOrDefault(o => o.Id == dealId);
                if (deal is null)
                {
                    missing.Add("فرصت فروش انتخابی در دسترس شما نیست.");
                    continue;
                }

                // The primary person first, then the customer's own line: a deal is about a negotiation, and a
                // message has to reach the human running it.
                var people = dealContacts.Where(d => d.OpportunityId == dealId)
                    .OrderByDescending(d => d.IsDecisionMaker)
                    .Select(d => linkedById.TryGetValue(d.ContactId, out var l) ? l : null)
                    .Where(p => p is not null)
                    .Select(p => p!)
                    .ToList();

                var account = deal.AccountId is { } aid ? accounts.FirstOrDefault(a => a.Id == aid) : null;
                var address = people
                    .Select(p => channel == MessageChannel.Sms
                        ? NormalizeFor(channel, p.Mobile) ?? NormalizeFor(channel, p.Phone)
                        : NormalizeFor(channel, p.Email))
                    .FirstOrDefault(a => a is not null)
                    ?? Pick(channel, account?.Phone, account?.Email, account?.Phone);

                if (address is null)
                {
                    missing.Add($"فرصت «{deal.Title}» مخاطب دارای نشانی ندارد.");
                    continue;
                }

                if (!Once(address, deal.Title)) continue;
                items.Add(new ResolvedTarget(address, deal.Title, deal.OwnerId, deal.LeadId, deal.AccountId,
                    people.FirstOrDefault()?.Id, deal.Id));
            }
        }

        return new Resolution(items, missing);
    }

    /// <summary>
    /// Chooses between the two addresses a record has, then puts the survivor in the form the provider wants:
    /// an Iranian mobile as 98 plus ten digits, an email lower-cased. A value that cannot be read that way is
    /// refused here rather than at the provider, so the row never enters a queue it cannot leave.
    /// </summary>
    /// <remarks>
    /// The order is always the address of the person first, the record's own address second, the other field
    /// last. Skipping the middle step is what made a lead's own email unreachable: a lead with no linked
    /// contact has its address on the lead row, and that is exactly where an operator expects it to be read.
    /// </remarks>
    private static string? Pick(MessageChannel channel, string? phone, string? email, string? fallback)
        => channel == MessageChannel.Sms
            ? NormalizeFor(channel, phone) ?? NormalizeFor(channel, fallback) ?? NormalizeFor(channel, email)
            : NormalizeFor(channel, email) ?? NormalizeFor(channel, fallback) ?? NormalizeFor(channel, phone);

    private static string? NormalizeFor(MessageChannel channel, string? value)
        => channel == MessageChannel.Sms
            ? MessageText.NormalizeMobile(value) ?? (LooksLikeNumber(value) ? MessageText.KeepDigits(value) : null)
            : MessageText.NormalizeEmail(value);

    private static bool LooksLikeNumber(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Any(char.IsDigit) &&
           new string(value.Where(char.IsDigit).ToArray()).Length >= 8;

    private string? Warning(SendMessageRequest request, MessagingSettings settings, string body,
        MessageText.Analysis analysis)
    {
        if (request.Channel != MessageChannel.Sms) return null;

        if (analysis.Segments > MessageText.SmsSegmentWarn)
            return $"این متن به {analysis.Segments} پیامک تقسیم می‌شود و به همان نسبت اعتبار مصرف می‌کند.";

        if (!MessagingStore.SmsReady(settings))
            return "کلید API یا شماره خط پیامک در تنظیمات کامل نشده است.";

        return null;
    }

    private async Task<IReadOnlyList<OutboundMessageDto>> MapManyAsync(IReadOnlyList<OutboundMessage> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var userNames = await UserNamesAsync(ct);

        var accountIds = rows.Where(r => r.AccountId is not null).Select(r => r.AccountId!.Value).Distinct()
            .ToList();
        var contactIds = rows.Where(r => r.ContactId is not null).Select(r => r.ContactId!.Value).Distinct()
            .ToList();

        var accounts = accountIds.Count == 0
            ? []
            : await Db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        var contacts = contactIds.Count == 0
            ? []
            : await Db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.FullName, ct);

        var ids = rows.Select(r => r.Id).ToList();
        var eventCounts = await Db.OutboundMessageEvents.AsNoTracking()
            .Where(e => ids.Contains(e.MessageId))
            .GroupBy(e => e.MessageId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return rows.Select(row =>
        {
            var analysis = MessageText.Analyze(row.Body);

            return new OutboundMessageDto(
                row.Id,
                row.BatchId,
                row.Channel,
                row.State,
                MessageStates.Label(row.State),
                row.Recipient,
                row.RecipientName,
                row.Subject,
                MessageText.Excerpt(row.Body),
                row.Sender,
                row.ProviderMessageId,
                row.ProviderBatchId,
                row.ProviderStateCode,
                row.ProviderStateName,
                row.Cost,
                row.Channel == MessageChannel.Sms ? analysis.Segments : 0,
                analysis.CharacterCount,
                row.CreatedAtUtc,
                row.ScheduledAtUtc,
                row.SubmittedAtUtc,
                row.DeliveredAtUtc,
                row.UpdatedAtUtc,
                row.Attempts,
                row.LastErrorCode,
                row.LastError,
                row.LeadId,
                row.AccountId,
                row.AccountId is { } accountId && accounts.TryGetValue(accountId, out var accountName)
                    ? accountName
                    : null,
                row.ContactId,
                row.ContactId is { } contactId && contacts.TryGetValue(contactId, out var contactName)
                    ? contactName
                    : null,
                row.OpportunityId,
                row.OwnerId,
                userNames.TryGetValue(row.OwnerId, out var ownerName) ? ownerName : null,
                row.CreatedById,
                row.CreatedById is { } creatorId && userNames.TryGetValue(creatorId, out var creatorName)
                    ? creatorName
                    : null,
                eventCounts.TryGetValue(row.Id, out var count) ? count : 0);
        }).ToList();
    }

    private static OutboundMessageEventDto MapEvent(OutboundMessageEvent e) => new(e.Id, e.Source, e.State,
        MessageStates.Label(e.State), e.EventName, e.ProviderStateCode, e.OccurredAtUtc, e.ReceivedAtUtc,
        e.Detail);

    private MessagingStatusDto Map(MessagingSettings s) => new(
        s.SmsEnabled,
        !string.IsNullOrWhiteSpace(s.SmsApiKey),
        Hint(s.SmsApiKey),
        s.SmsBaseUrl,
        s.SmsLineNumber,
        s.LastSmsStatusAtUtc,
        s.EmailEnabled,
        !string.IsNullOrWhiteSpace(s.EmailApiKey),
        Hint(s.EmailApiKey),
        s.EmailBaseUrl,
        s.EmailFrom,
        s.EmailReplyTo,
        s.EmailWebhookId,
        s.EmailWebhookUrl,
        !string.IsNullOrWhiteSpace(s.EmailWebhookSecret),
        Hint(s.EmailWebhookSecret),
        PublicRoot(s),
        s.LastError,
        s.UpdatedAtUtc);

    /// <summary>Enough to recognise a key on screen without making the response worth stealing.</summary>
    private static string? Hint(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return null;
        var text = secret.Trim();
        return text.Length <= 8 ? "••••" : $"••••{text[^4..]}";
    }

    /// <summary>
    /// The configured host, falling back to what the deployment says it is. The second key is the one every
    /// other integration already sets (Telefonchy's callback is built from it), so a server that was deployed
    /// once does not need a second variable before a Resend webhook can be registered.
    /// </summary>
    private string? PublicRoot(MessagingSettings settings)
        => !string.IsNullOrWhiteSpace(settings.PublicBaseUrl)
            ? settings.PublicBaseUrl
            : config["Orbit:PublicBaseUrl"] ?? config["Orbit:Integrations:PublicBaseUrl"];

    /// <summary>The bare address inside a <c>Name &lt;mail@example.com&gt;</c> sender.</summary>
    private static string? SenderAddress(string? from)
    {
        if (string.IsNullOrWhiteSpace(from)) return null;
        var start = from.IndexOf('<');
        var end = from.IndexOf('>', start + 1);
        return start >= 0 && end > start ? from[(start + 1)..end].Trim() : from.Trim();
    }

    private static bool LooksLikeNewSecret(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Trim().Length >= 8;

    private static string RequireValue(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"{label} نمی‌تواند خالی باشد.");
        return value.Trim();
    }

    private static IQueryable<OutboundMessage> Apply(IQueryable<OutboundMessage> query, MessageFilters f)
    {
        if (f.Channel is { } channel) query = query.Where(m => m.Channel == channel);
        if (f.State is { } state) query = query.Where(m => m.State == state);
        if (f.OnlyFinal) query = query.Where(m => m.State == MessageState.Delivered
                                                  || m.State == MessageState.Opened
                                                  || m.State == MessageState.Undeliverable
                                                  || m.State == MessageState.Failed
                                                  || m.State == MessageState.Cancelled);
        if (f.OnlyOpen) query = query.Where(m => m.State == MessageState.Queued
                                                 || m.State == MessageState.Scheduled
                                                 || m.State == MessageState.Submitted
                                                 || m.State == MessageState.Pending);
        if (f.BatchId is { } batch) query = query.Where(m => m.BatchId == batch);
        if (f.LeadId is { } lead) query = query.Where(m => m.LeadId == lead);
        if (f.AccountId is { } account) query = query.Where(m => m.AccountId == account);
        if (f.ContactId is { } contact) query = query.Where(m => m.ContactId == contact);
        if (f.OpportunityId is { } deal) query = query.Where(m => m.OpportunityId == deal);
        if (f.FromUtc is { } from) query = query.Where(m => m.CreatedAtUtc >= from);
        if (f.ToUtc is { } to) query = query.Where(m => m.CreatedAtUtc < to);

        return query;
    }

    private static readonly IReadOnlyDictionary<string, LambdaExpression> SortMap =
        new Dictionary<string, LambdaExpression>(StringComparer.OrdinalIgnoreCase)
        {
            ["createdAt"] = Key<OutboundMessage, DateTime>(m => m.CreatedAtUtc),
            ["state"] = Key<OutboundMessage, MessageState>(m => m.State),
            ["channel"] = Key<OutboundMessage, MessageChannel>(m => m.Channel),
            ["recipient"] = Key<OutboundMessage, string>(m => m.Recipient),
            ["deliveredAt"] = Key<OutboundMessage, DateTime?>(m => m.DeliveredAtUtc),
            ["cost"] = Key<OutboundMessage, decimal?>(m => m.Cost)
        };
}
