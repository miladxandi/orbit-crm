using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;
using static Orbit.Infrastructure.Services.TelefonchyGateway;
using static Orbit.Infrastructure.Services.TelefonchyLimits;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// The screen-facing half of the Telefonchy integration: settings, reports, links, audio and the outbound
/// actions. Every member answers for the signed-in user, so permissions and data scope are applied here,
/// while the pull work itself lives in <see cref="TelefonchySync"/>, which the background worker runs
/// without a session.
/// </summary>
public class TelefonchyService(OrbitDbContext db, ICurrentUser currentUser, IConfiguration config,
    ITelefonchyGateway gateway, TelefonchyWriter writer, TelefonchySync sync)
    : ServiceBase(db, currentUser), ITelefonchyService
{
    private static readonly TimeSpan JsonTimeout = TimeSpan.FromSeconds(20);
    private const int VoicemailListSize = 100;

    // ---------------------------------------------------------------- settings

    public async Task<TelefonchyStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);
        return await BuildStatusAsync(ct);
    }

    public async Task<TelefonchyStatusDto> UpdateAsync(UpdateTelefonchySettingsRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyManage);

        var settings = await writer.SettingsAsync(ct);
        var now = DateTime.UtcNow;
        var changed = new List<string>();

        var baseUrl = (request.BaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttps)
            throw new DomainRuleException("آدرس وب‌سرویس باید یک نشانی کامل با HTTPS باشد.");

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZoneId, out _))
            throw new DomainRuleException($"منطقه زمانی «{request.TimeZoneId}» روی این سرور شناخته نیست.");

        if (request.DefaultOwnerId is { } owner && !await ActiveUserAsync(owner, ct))
            throw new NotFoundException("کاربر", owner);

        // Without a fallback owner, a caller no extension maps to has nowhere to go.
        if (request.Enabled && (request.DefaultOwnerId ?? settings.DefaultOwnerId) is null)
            throw new DomainRuleException(
                "برای فعال‌سازی تلفنچی، مالک پیش‌فرض تماس‌های بی‌نام را انتخاب کنید.");

        Track(changed, "آدرس وب‌سرویس", settings.BaseUrl != baseUrl);
        settings.BaseUrl = baseUrl;

        // A blank field means "leave the stored token alone", so the screen never has to echo the secret.
        if (!string.IsNullOrWhiteSpace(request.Token))
        {
            var token = request.Token.Trim();
            if (token.Length < 12) throw new DomainRuleException("توکن وب‌سرویس معتبر به نظر نمی‌رسد.");
            Track(changed, "توکن وب‌سرویس", token != settings.Token);
            settings.Token = token;
        }
        else if (request.Token is not null && string.IsNullOrWhiteSpace(settings.Token))
        {
            throw new DomainRuleException("توکن وب‌سرویس را وارد کنید.");
        }

        Track(changed, "سرویس", settings.ServiceId != request.ServiceId);
        settings.ServiceId = Clip(request.ServiceId, ServiceId);

        Track(changed, "منطقه زمانی", settings.TimeZoneId != request.TimeZoneId);
        settings.TimeZoneId = request.TimeZoneId.Trim();

        Track(changed, "ثبت خودکار در CRM", settings.AutoLogCalls != request.AutoLogCalls);
        settings.AutoLogCalls = request.AutoLogCalls;

        Track(changed, "تطبیق خودکار با شماره", settings.AutoMatchByPhone != request.AutoMatchByPhone);
        settings.AutoMatchByPhone = request.AutoMatchByPhone;

        Track(changed, "تحلیل خودکار تماس", settings.AutoAnalysis != request.AutoAnalysis);
        settings.AutoAnalysis = request.AutoAnalysis;

        Track(changed, "دریافت صدای مکالمه", settings.FetchRecordings != request.FetchRecordings);
        settings.FetchRecordings = request.FetchRecordings;

        Track(changed, "مالک پیش‌فرض", settings.DefaultOwnerId != request.DefaultOwnerId);
        settings.DefaultOwnerId = request.DefaultOwnerId;

        var interval = Math.Clamp(request.SyncIntervalMinutes == 0 ? 10 : request.SyncIntervalMinutes, 1, 1440);
        Track(changed, "فاصله همگام‌سازی", settings.SyncIntervalMinutes != interval);
        settings.SyncIntervalMinutes = interval;

        Track(changed, "وضعیت فعال", settings.Enabled != request.Enabled);
        settings.Enabled = request.Enabled;

        // First save mints the key too, so the hook URLs are never left blank for someone who does not
        // know they have to rotate it.
        if (request.RotateWebhookSecret || string.IsNullOrWhiteSpace(settings.WebhookSecret))
        {
            var freshlyMinted = string.IsNullOrWhiteSpace(settings.WebhookSecret);
            settings.WebhookSecret = Convert.ToHexString(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            changed.Add(freshlyMinted
                ? "کلید وب‌هوک ساخته شد"
                : "کلید وب‌هوک (نشانی‌های قبلی باطل شد)");
        }

        settings.UpdatedAtUtc = now;

        if (changed.Count > 0)
        {
            // The settings row is not change-audited, so the timeline carries who touched what.
            Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "تنظیمات تلفنچی به‌روزرسانی شد", now,
                ActorId, string.Join("، ", changed)));
            await Db.SaveChangesAsync(ct);
        }

        return await BuildStatusAsync(ct);
    }

    // ---------------------------------------------------------------- connection test

    public async Task<TelefonchyConnectionTestDto> TestConnectionAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyManage);

        var settings = await writer.SettingsAsync(ct);
        var cred = Cred(settings);
        var probe = await gateway.ProbeAsync(cred, ct);
        var notes = new List<string>();
        var services = 0;
        var calls = 0;
        string? serverTime = null;
        string? error = probe.Error;

        try
        {
            var data = await gateway.GetAsync(cred, "services", null, ct);
            services = CountOf(data, "services");
            notes.Add($"سرویس‌ها: {services}");
        }
        catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException or TaskCanceledException)
        {
            error ??= ex.Message;
            notes.Add("خواندن سرویس‌ها ناموفق بود");
        }

        if (settings.ServiceId is { Length: > 0 } serviceId)
        {
            try
            {
                var data = await gateway.GetAsync(cred, "calls",
                    [("service_id", serviceId), ("page", "1")], ct);
                calls = Child(data, "paginator") is { } pager ? Number(pager, "total_items") ?? 0 : 0;
                notes.Add($"ضبط تماس در سرویس: {calls}");
            }
            catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException or TaskCanceledException)
            {
                error ??= ex.Message;
                notes.Add("خواندن گزارش تماس‌ها ناموفق بود");
            }
        }
        else
        {
            notes.Add("سرویس انتخاب نشده است");
        }

        try
        {
            var data = await gateway.GetAsync(cred, "current/date", null, ct);
            serverTime = FirstOf(data, "gregorian", "date", "datetime", "jalali");
            notes.Add("ساعت سرور خوانده شد");
        }
        catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException or TaskCanceledException)
        {
            // Documented only against the older host, so its absence says nothing about the token.
            notes.Add("مسیر ساعت سرور روی این میزبان پاسخ نداد");
        }

        var ok = probe.Ok && error is null;
        settings.LastError = ok ? null : Clip(error ?? "اتصال کامل برقرار نشد", Error);
        settings.UpdatedAtUtc = DateTime.UtcNow;
        await Db.SaveChangesAsync(ct);

        return new TelefonchyConnectionTestDto(ok, string.Join(" | ", notes), probe.LatencyMs, services, calls,
            serverTime, error);
    }

    // ---------------------------------------------------------------- overview

    public async Task<TelefonchyOverviewDto> OverviewAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var status = await BuildStatusAsync(ct);
        var dayStart = DayStartUtc(DateTime.UtcNow);
        var calls = Scoped(Db.TelefonchyCalls);

        var counters = new TelefonchyCountersDto(
            await calls.CountAsync(ct),
            await calls.CountAsync(c => c.MatchState == TelefonchyMatchState.Unmatched, ct),
            await calls.CountAsync(c => (c.TalkSeconds ?? 0) > 0, ct),
            await calls.CountAsync(c => (c.TalkSeconds ?? 0) == 0 && c.StatusRaw != null, ct),
            await calls.SumAsync(c => c.TalkSeconds ?? 0, ct),
            await calls.CountAsync(c => c.RecordingState == TelefonchyRecordingState.Stored, ct),
            await calls.CountAsync(c => c.AnalysisState == TelefonchyAnalysisState.Requested ||
                                         c.AnalysisState == TelefonchyAnalysisState.Running, ct),
            await Db.TelefonchyEvents.CountAsync(e => e.ReceivedAtUtc >= dayStart, ct));

        var lines = await Db.TelefonchyLines.AsNoTracking().OrderByDescending(l => l.RefreshedAtUtc)
            .Select(l => new TelefonchyLineDto(l.ServiceId, l.Number, l.TrunkId, l.CreditValue,
                l.CreditExpiresAt, l.RefreshedAtUtc)).ToListAsync(ct);

        var extensions = await Db.TelefonchyExtensions.AsNoTracking().Include(e => e.User)
            .OrderBy(e => e.ServiceId).ThenBy(e => e.Number)
            .Select(e => new TelefonchyExtensionDto(e.ServiceId, e.Number, e.Name, e.UserId,
                e.User == null ? null : e.User.DisplayName, e.RefreshedAtUtc)).ToListAsync(ct);

        var operators = await Db.TelefonchyOperators.AsNoTracking()
            .OrderByDescending(o => o.IsOnline).ThenBy(o => o.Exten)
            .Select(o => new TelefonchyOperatorDto(o.ServiceId, o.Exten, o.Name, o.State, o.StateLabel,
                o.IsOnline, o.StateChangedAtUtc)).ToListAsync(ct);

        return new TelefonchyOverviewDto(status, counters, lines, extensions, operators);
    }

    // ---------------------------------------------------------------- calls

    public async Task<PagedResult<TelefonchyCallDto>> ListCallsAsync(TelefonchyCallFilters filters,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        IQueryable<TelefonchyCall> query = Scoped(Db.TelefonchyCalls)
            .Include(c => c.Lead).Include(c => c.Account).Include(c => c.Contact)
            .Include(c => c.Opportunity).Include(c => c.Owner);

        if (!string.IsNullOrWhiteSpace(filters.Direction))
        {
            var direction = filters.Direction.Trim().ToLowerInvariant();
            query = query.Where(c => c.DirectionRaw != null && c.DirectionRaw.ToLower() == direction);
        }

        if (!string.IsNullOrWhiteSpace(filters.Status))
        {
            var status = filters.Status.Trim().ToUpperInvariant();
            query = query.Where(c => c.StatusRaw != null && c.StatusRaw.ToUpper() == status);
        }

        if (filters.MatchState is { } matchState) query = query.Where(c => c.MatchState == matchState);
        if (filters.AnalysisState is { } analysisState)
            query = query.Where(c => c.AnalysisState == analysisState);

        if (filters.HasRecording == true)
            query = query.Where(c => c.RecordingState == TelefonchyRecordingState.Stored);
        else if (filters.HasRecording == false)
            query = query.Where(c => c.RecordingState != TelefonchyRecordingState.Stored);

        if (filters.ContactId is { } contactId) query = query.Where(c => c.ContactId == contactId);
        if (filters.AccountId is { } accountId) query = query.Where(c => c.AccountId == accountId);
        if (filters.LeadId is { } leadId) query = query.Where(c => c.LeadId == leadId);
        if (filters.OwnerId is { } ownerId) query = query.Where(c => c.OwnerId == ownerId);
        if (filters.OnlyMine) query = query.Where(c => c.OwnerId == ActorId);
        if (!string.IsNullOrWhiteSpace(filters.Exten))
            query = query.Where(c => c.ExtenNumber == filters.Exten.Trim());
        if (filters.FromUtc is { } from) query = query.Where(c => c.ReceivedAtUtc >= from);
        if (filters.ToUtc is { } to) query = query.Where(c => c.ReceivedAtUtc <= to);

        query = Search(query, filters.Q, c => (string?)c.Cuid, c => c.SourceNumber, c => c.DestNumber,
            c => c.ExtenName, c => c.SourceContactName, c => c.DestContactName, c => c.ProviderNote,
            c => c.Account!.Name, c => c.Contact!.FullName);

        query = Sort(query, filters.Sort, filters.Dir, CallSortMap,
            Key<TelefonchyCall, DateTime>(c => c.ReceivedAtUtc));

        var page = await ToPagedAsync(query, filters, ct);
        var names = await UserNamesAsync(ct);
        return new PagedResult<TelefonchyCallDto>(page.Items.Select(c => MapCall(c, names)).ToList(), page.Page,
            page.PageSize, page.TotalCount);
    }

    public async Task<TelefonchyCallDetailDto> GetCallAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyCalls.AsNoTracking()
            .Include(c => c.Lead).Include(c => c.Account).Include(c => c.Contact)
            .Include(c => c.Opportunity).Include(c => c.Owner)
            .FirstOrDefaultAsync(c => c.Id == id, ct);

        if (row is null) throw new NotFoundException("ضبط تماس", id);
        RequireVisible(row.OwnerId, "ضبط تماس", id);

        return await DetailAsync(row, ct);
    }

    public async Task<TelefonchyCallDetailDto> LinkAsync(Guid id, LinkTelefonchyCallRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyCalls.FirstOrDefaultAsync(c => c.Id == id, ct)
                  ?? throw new NotFoundException("ضبط تماس", id);

        RequireAccess(row.OwnerId);

        if (request.OwnerId is { } owner && owner != row.OwnerId)
        {
            RequireAccess(owner);
            if (!await ActiveUserAsync(owner, ct)) throw new NotFoundException("کاربر", owner);
            row.OwnerId = owner;
        }

        if (request.ContactId is { } contactId)
        {
            if (!await Db.Contacts.AnyAsync(c => c.Id == contactId && !c.IsDeleted, ct))
                throw new NotFoundException("تماس‌گیرنده", contactId);

            row.ContactId = contactId;
        }

        if (request.AccountId is { } accountId)
        {
            if (!await Db.Accounts.AnyAsync(a => a.Id == accountId && !a.IsDeleted, ct))
                throw new NotFoundException("مشتری", accountId);

            row.AccountId = accountId;
        }

        if (request.LeadId is { } leadId)
        {
            if (!await Db.Leads.AnyAsync(l => l.Id == leadId && !l.IsDeleted, ct))
                throw new NotFoundException("لید", leadId);

            row.LeadId = leadId;
        }

        if (request.OpportunityId is { } dealId)
        {
            if (!await Db.Opportunities.AnyAsync(o => o.Id == dealId && !o.IsDeleted, ct))
                throw new NotFoundException("فرصت", dealId);

            row.OpportunityId = dealId;
        }

        var now = DateTime.UtcNow;
        row.MatchState = request.KeepMatching ? TelefonchyMatchState.Manual : TelefonchyMatchState.Ignored;
        row.MatchedAtUtc = now;
        row.UpdatedAtUtc = now;

        // A manual link is often exactly what was missing for the call to become a CRM record.
        var settings = await writer.SettingsAsync(ct);
        if (request.KeepMatching && settings.AutoLogCalls) await writer.LogToCrmAsync(row, now, ct);

        await Db.SaveChangesAsync(ct);

        await Db.Entry(row).Reference(c => c.Lead).LoadAsync(ct);
        await Db.Entry(row).Reference(c => c.Account).LoadAsync(ct);
        await Db.Entry(row).Reference(c => c.Contact).LoadAsync(ct);
        await Db.Entry(row).Reference(c => c.Opportunity).LoadAsync(ct);
        await Db.Entry(row).Reference(c => c.Owner).LoadAsync(ct);

        return await DetailAsync(row, ct);
    }

    // ---------------------------------------------------------------- audio

    public async Task<(string FileName, string ContentType, Stream Content)> OpenRecordingAsync(Guid id,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyCalls.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct)
                  ?? throw new NotFoundException("ضبط تماس", id);

        RequireVisible(row.OwnerId, "ضبط تماس", id);

        return (row.FileName ?? $"{row.Cuid}.mp3", row.RecordingContentType ?? "audio/mpeg",
            OpenRead(StoredRecording(row)));
    }

    public async Task<TelefonchyCallDetailDto> FetchRecordingAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyCalls.FirstOrDefaultAsync(c => c.Id == id, ct)
                  ?? throw new NotFoundException("ضبط تماس", id);

        RequireAccess(row.OwnerId);

        if (row.RecordingState == TelefonchyRecordingState.Stored && row.RecordingPath is not null &&
            File.Exists(sync.StoredPath(row.RecordingPath)))
            return await DetailAsync(row, ct);

        var settings = await writer.SettingsAsync(ct);
        await sync.PullRecordingAsync(row, settings, ct);

        return await DetailAsync(row, ct);
    }

    // ---------------------------------------------------------------- analysis

    public async Task<TelefonchyCallDetailDto> RequestAnalysisAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyCalls.FirstOrDefaultAsync(c => c.Id == id, ct)
                  ?? throw new NotFoundException("ضبط تماس", id);

        RequireAccess(row.OwnerId);

        var settings = await writer.SettingsAsync(ct);
        var data = await gateway.PostAsync(Cred(settings), "calls/analysis/request",
            new { service_id = ServiceOf(settings, row), cuid = row.Cuid }, ct);

        var now = DateTime.UtcNow;
        row.AnalysisState = TelefonchyAnalysisState.Requested;
        row.AnalysisStatusRaw = Clip(FirstOf(data, "analysis_status", "status"), Status) ?? row.AnalysisStatusRaw;
        row.AnalysisRequestedAtUtc = now;
        row.UpdatedAtUtc = now;
        await Db.SaveChangesAsync(ct);

        return await DetailAsync(row, ct);
    }

    public async Task<TelefonchyCallDetailDto> RefreshAnalysisAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyCalls.FirstOrDefaultAsync(c => c.Id == id, ct)
                  ?? throw new NotFoundException("ضبط تماس", id);

        RequireAccess(row.OwnerId);

        var settings = await writer.SettingsAsync(ct);
        var data = await gateway.GetAsync(Cred(settings), "calls/analysis/show",
            [("service_id", ServiceOf(settings, row)), ("cuid", row.Cuid)], ct);

        TelefonchySync.ApplyAnalysis(row, data, DateTime.UtcNow);
        if (row.AnalysisState == TelefonchyAnalysisState.Completed)
            await writer.ApplyAnalysisToCallAsync(row, DateTime.UtcNow, ct);
        await Db.SaveChangesAsync(ct);

        return await DetailAsync(row, ct);
    }

    // ---------------------------------------------------------------- sync

    public async Task<TelefonchySyncResultDto> SyncCallsAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyManage);
        return await sync.PullCallsAsync(ct);
    }

    public async Task<TelefonchySyncResultDto> SyncDirectoryAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyManage);
        return await sync.PullDirectoryAsync(ct);
    }

    // ---------------------------------------------------------------- events

    public async Task<PagedResult<TelefonchyEventDto>> ListEventsAsync(TelefonchyEventFilters filters,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        IQueryable<TelefonchyEvent> query = Db.TelefonchyEvents.AsNoTracking()
            .Include(e => e.Contact).Include(e => e.Account);

        if (filters.Kind is { } kind) query = query.Where(e => e.Kind == kind);
        if (filters.State is { } state) query = query.Where(e => e.State == state);
        if (filters.FromUtc is { } from) query = query.Where(e => e.ReceivedAtUtc >= from);
        if (filters.ToUtc is { } to) query = query.Where(e => e.ReceivedAtUtc <= to);

        query = Search(query, filters.Q, e => e.Cuid, e => e.SourceNumber, e => e.DestNumber, e => e.EventName,
            e => e.IvrDigits);

        var page = await ToPagedAsync(query.OrderByDescending(e => e.ReceivedAtUtc), filters, ct);
        return new PagedResult<TelefonchyEventDto>(page.Items.Select(MapEvent).ToList(), page.Page,
            page.PageSize, page.TotalCount);
    }

    // ---------------------------------------------------------------- voicemail

    /// <summary>
    /// Only voicemails Orbit downloaded appear here: the provider documents a download-by-file-id route and
    /// no list route at all, so there is nothing to sync until a file is fetched.
    /// </summary>
    public async Task<IReadOnlyList<TelefonchyVoicemailDto>> ListVoicemailsAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var rows = await Db.TelefonchyVoicemails.AsNoTracking().Include(v => v.FetchedBy)
            .OrderByDescending(v => v.FetchedAtUtc).Take(VoicemailListSize).ToListAsync(ct);

        return rows.Select(MapVoicemail).ToList();
    }

    public async Task<TelefonchyVoicemailDto> FetchVoicemailAsync(string fileId, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var settings = await writer.SettingsAsync(ct);
        var row = await sync.PullVoicemailAsync(fileId, settings, Current.UserId, ct);

        await Db.Entry(row).Reference(v => v.FetchedBy).LoadAsync(ct);
        return MapVoicemail(row);
    }

    public async Task<TelefonchyVoicemailDto> MarkVoicemailHeardAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyVoicemails.Include(v => v.FetchedBy)
            .FirstOrDefaultAsync(v => v.Id == id, ct)
            ?? throw new NotFoundException("پیام صوتی", id);

        if (!row.IsHeard)
        {
            row.IsHeard = true;
            row.HeardAtUtc = DateTime.UtcNow;
            row.FetchedById ??= ActorId;
            await Db.SaveChangesAsync(ct);
        }

        return MapVoicemail(row);
    }

    public async Task<(TelefonchyVoicemailDto Meta, Stream Content)> OpenVoicemailAsync(Guid id,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchyVoicemails.AsNoTracking().Include(v => v.FetchedBy)
            .FirstOrDefaultAsync(v => v.Id == id, ct)
            ?? throw new NotFoundException("پیام صوتی", id);

        var path = sync.StoredPath(row.StoragePath);
        if (!File.Exists(path)) throw new DomainRuleException("فایل پیام صوتی روی این سرور نیست.");

        return (MapVoicemail(row), OpenRead(path));
    }

    // ---------------------------------------------------------------- outbound calling

    public async Task<TelefonchySmartCallDto> ClickToCallAsync(TelefonchyClickToCallRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);
        Require(Permissions.CallsManage);

        var settings = await writer.SettingsAsync(ct);
        if (!settings.Enabled) throw new DomainRuleException("یکپارچه‌سازی تلفنچی غیرفعال است.");

        var exten = Clip(request.Exten?.Trim(), Exten) ?? await MyExtensionNumberAsync(ct)
                    ?? throw new DomainRuleException(
                        "داخلی شما به تلفنچی وصل نشده است. در تنظیمات تلفنچی داخلی خود را مشخص کنید.");

        var to = DialedNumber(request.To);
        var serviceId = Clip(settings.ServiceId, ServiceId)
                        ?? throw new DomainRuleException("در تنظیمات تلفنچی، سرویس مورد نظر را انتخاب کنید.");

        var data = await gateway.GetAsync(Cred(settings), "smartcall",
            [("service_id", serviceId), ("exten", exten), ("to", to)], ct);

        var now = DateTime.UtcNow;
        var requestId = Clip(Real(FirstOf(data, "request_id", "id")) ?? Guid.NewGuid().ToString("N"), Ids)!;

        var row = await Db.TelefonchySmartCalls.FirstOrDefaultAsync(s => s.RequestId == requestId, ct);
        if (row is null)
        {
            row = new TelefonchySmartCall
            {
                RequestId = requestId,
                ServiceId = serviceId,
                CreatedById = ActorId,
                CreatedAtUtc = now
            };
            Db.TelefonchySmartCalls.Add(row);
        }

        row.Exten = Clip(exten, Exten)!;
        row.Destination = Clip(to, PhoneNumber)!;
        row.CallStatus = Clip(Real(FirstOf(data, "call_status", "status")) ?? "requested", Status)!;
        row.Cuid = Clip(Real(Text(data, "cuid")), Cuid) ?? row.Cuid;
        row.OriginatedCallId =
            Clip(Real(FirstOf(data, "originated_call_id", "call_id")), Ids) ?? row.OriginatedCallId;
        row.FailureReason = Clip(Real(Text(data, "failure_reason")), 500) ?? row.FailureReason;
        row.LeadId = request.LeadId ?? row.LeadId;
        row.AccountId = request.AccountId ?? row.AccountId;
        row.ContactId = request.ContactId ?? row.ContactId;
        row.UpdatedAtUtc = now;

        Db.Activities.Add(Activity.Create(ActivityType.Call, "تماس سریع ثبت شد", now, ActorId,
            $"شماره {to} از داخلی {exten}", leadId: row.LeadId, accountId: row.AccountId,
            contactId: row.ContactId,
            metadata: new { request_id = row.RequestId, status = row.CallStatus }));

        await Db.SaveChangesAsync(ct);
        return await MapSmartCallAsync(row, ct);
    }

    public async Task<TelefonchySmartCallDto> RefreshSmartCallAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var row = await Db.TelefonchySmartCalls.FirstOrDefaultAsync(s => s.Id == id, ct)
                  ?? throw new NotFoundException("درخواست تماس", id);

        if (row.CreatedById != ActorId) RequireAccess(row.CreatedById);

        var settings = await writer.SettingsAsync(ct);
        var data = await gateway.GetAsync(Cred(settings),
            $"smartcall/status/{Uri.EscapeDataString(row.RequestId)}", null, ct);

        var now = DateTime.UtcNow;
        row.CallStatus = Clip(Real(FirstOf(data, "status", "call_status")) ?? row.CallStatus, Status)!;
        row.Cuid = Clip(Real(FirstOf(data, "cuid", "unique_id")), Cuid) ?? row.Cuid;
        row.OriginatedCallId =
            Clip(Real(FirstOf(data, "originated_call_id", "call_id")), Ids) ?? row.OriginatedCallId;
        row.FailureReason = Clip(Real(FirstOf(data, "failure_reason", "message")), 500) ?? row.FailureReason;
        row.UpdatedAtUtc = now;
        await Db.SaveChangesAsync(ct);

        return await MapSmartCallAsync(row, ct);
    }

    public async Task<IReadOnlyList<TelefonchySmartCallDto>> RecentSmartCallsAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        IQueryable<TelefonchySmartCall> query = Db.TelefonchySmartCalls.AsNoTracking();
        if (!Current.Has(Permissions.TelefonchyManage)) query = query.Where(s => s.CreatedById == ActorId);

        var rows = await query.OrderByDescending(s => s.CreatedAtUtc).Take(20).ToListAsync(ct);
        var names = await UserNamesAsync(ct);

        return rows.Select(s => MapSmartCall(s, names)).ToList();
    }

    // ---------------------------------------------------------------- reference routes

    public async Task<IReadOnlyList<TelefonchyProvinceDto>> CitiesAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var settings = await writer.SettingsAsync(ct);

        JsonElement data;
        try
        {
            data = await gateway.GetAsync(Cred(settings), "locations", null, ct);
        }
        catch (TelefonchyApiException ex) when (ex.Code is 404 or 401)
        {
            throw new DomainRuleException(
                "مسیر لیست شهرها روی این میزبان وب‌سرویس پاسخ نداد؛ در مستندات فقط برای نشانی قدیمی آمده است.");
        }

        var provinces = new Dictionary<string, List<TelefonchyCityDto>>(StringComparer.Ordinal);

        foreach (var item in EnumerateObjects(data, "locations", "provinces"))
        {
            var city = Real(FirstOf(item, "location", "name", "city"));
            if (city is null) continue;

            var province = Real(FirstOf(item, "province", "state")) ?? "بدون استان";
            var id = Real(FirstOf(item, "id", "location_id", "code")) ?? city;

            if (!provinces.TryGetValue(province, out var list)) provinces[province] = list = [];
            list.Add(new TelefonchyCityDto(Clip(id, 32)!, Clip(city, Name)!));
        }

        return provinces.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new TelefonchyProvinceDto(p.Key,
                p.Value.OrderBy(c => c.Name, StringComparer.Ordinal).ToList()))
            .ToList();
    }

    public async Task<TelefonchyServerTimeDto> ServerTimeAsync(CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyView);

        var settings = await writer.SettingsAsync(ct);
        var data = await gateway.GetAsync(Cred(settings), "current/date", null, ct);
        var body = Child(data, "date") is { ValueKind: JsonValueKind.Object } inner ? inner : data;

        var unix = Number(body, "unix") ?? Number(body, "timestamp") ?? Number(body, "now");
        var gregorian = Real(FirstOf(body, "gregorian", "date", "datetime", "iso"));
        var jalali = Real(FirstOf(body, "jalali", "persian", "shamsi"));

        if (unix is null && gregorian is null && jalali is null)
            throw new DomainRuleException("پاسخ ساعت سرور تلفنچی قابل خواندن نبود.");

        return new TelefonchyServerTimeDto(unix ?? 0, jalali, gregorian);
    }

    public async Task AssignExtensionAsync(string number, Guid? userId, CancellationToken ct = default)
    {
        Require(Permissions.TelefonchyManage);

        var wanted = Clip(number, Exten) ?? throw new DomainRuleException("شماره داخلی معتبر نیست.");

        var row = await Db.TelefonchyExtensions.FirstOrDefaultAsync(e => e.Number == wanted, ct)
                  ?? throw new NotFoundException("داخلی", wanted);

        if (userId is { } id)
        {
            var user = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && !u.IsDeleted, ct)
                       ?? throw new NotFoundException("کاربر", id);

            if (!user.IsActive) throw new DomainRuleException($"«{user.DisplayName}» غیرفعال است.");

            // One person per extension keeps the owner of an imported call unambiguous.
            var taken = await Db.TelefonchyExtensions.AsNoTracking().FirstOrDefaultAsync(
                e => e.UserId == userId && e.Number != wanted, ct);
            if (taken is not null)
                throw new DomainRuleException($"این کاربر قبلاً داخلی {taken.Number} را دارد.");
        }

        row.UserId = userId;
        await Db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- internals

    private async Task<TelefonchyStatusDto> BuildStatusAsync(CancellationToken ct)
    {
        var settings = await writer.SettingsAsync(ct);
        var names = await UserNamesAsync(ct);
        var hasToken = !string.IsNullOrWhiteSpace(settings.Token);

        var serviceIds = await Db.TelefonchyLines.AsNoTracking().Select(l => l.ServiceId).Distinct()
            .OrderBy(x => x).ToListAsync(ct);

        return new TelefonchyStatusDto(
            settings.Enabled,
            hasToken,
            hasToken ? Mask(settings.Token!) : null,
            settings.BaseUrl,
            settings.ServiceId,
            serviceIds,
            hasToken ? HookUrl(settings, "event") : null,
            hasToken ? HookUrl(settings, "event") : null,
            hasToken ? HookUrl(settings, "cdr") : null,
            hasToken ? HookUrl(settings, "ivr") : null,
            settings.AutoLogCalls,
            settings.AutoMatchByPhone,
            settings.AutoAnalysis,
            settings.FetchRecordings,
            settings.TimeZoneId,
            settings.DefaultOwnerId,
            settings.DefaultOwnerId is { } id ? names.GetValueOrDefault(id) : null,
            settings.SyncIntervalMinutes,
            settings.LastCallSyncAtUtc,
            settings.LastOperatorSyncAtUtc,
            settings.LastWebhookAtUtc,
            settings.LastError,
            settings.UpdatedAtUtc);
    }

    private TelefonchyCredentials Cred(TelefonchySettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Token))
            throw new DomainRuleException("توکن وب‌سرویس تلفنچی تنظیم نشده است.");

        return new TelefonchyCredentials(settings.BaseUrl, settings.Token, JsonTimeout);
    }

    private static string ServiceOf(TelefonchySettings settings, TelefonchyCall row)
        => row.ServiceId ?? settings.ServiceId
           ?? throw new DomainRuleException("در تنظیمات تلفنچی، سرویس مورد نظر را انتخاب کنید.");

    private Task<bool> ActiveUserAsync(Guid id, CancellationToken ct)
        => Db.Users.AnyAsync(u => u.Id == id && !u.IsDeleted && u.IsActive, ct);

    private async Task<string?> MyExtensionNumberAsync(CancellationToken ct)
        => await Db.TelefonchyExtensions.AsNoTracking().Where(e => e.UserId == Current.UserId)
            .Select(e => e.Number).FirstOrDefaultAsync(ct);

    /// <summary>Accepts Persian digits and separators, but only a number the trunk can actually dial.</summary>
    private static string DialedNumber(string raw)
    {
        if (TelefonchyMatcher.LooksMasked(raw))
            throw new DomainRuleException("شماره مقصد کامل نیست.");

        var latin = TelefonchyMatcher.Latinize(raw)?.Replace(" ", string.Empty);
        if (string.IsNullOrEmpty(latin) || latin.Length is < 4 or > 20)
            throw new DomainRuleException("شماره مقصد معتبر نیست.");

        return latin;
    }

    private static void Track(List<string> changed, string label, bool isChanged)
    {
        if (isChanged) changed.Add(label);
    }

    /// <summary>Only the tail is shown: enough to tell two tokens apart, not enough to use one.</summary>
    private static string Mask(string token) => token.Length <= 6 ? "••••" : $"••••{token[^4..]}";

    private string? HookUrl(TelefonchySettings settings, string kind)
    {
        if (string.IsNullOrWhiteSpace(settings.WebhookSecret)) return null;

        var path = $"/api/integrations/telefonchy/hooks/{kind}/{settings.WebhookSecret}";
        var publicBase = config["Orbit:Integrations:PublicBaseUrl"]?.TrimEnd('/');
        return string.IsNullOrWhiteSpace(publicBase) ? path : $"{publicBase}{path}";
    }

    private string StoredRecording(TelefonchyCall row)
    {
        if (row.RecordingState != TelefonchyRecordingState.Stored || row.RecordingPath is null)
            throw new DomainRuleException("صدای این تماس در Orbit ذخیره نشده است.");

        var path = sync.StoredPath(row.RecordingPath);
        if (!File.Exists(path))
            throw new DomainRuleException("فایل صوتی ذخیره‌شده روی این سرور پیدا نشد؛ دوباره دریافتش کنید.");

        return path;
    }

    private static FileStream OpenRead(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static int CountOf(JsonElement data, string name)
        => data.ValueKind == JsonValueKind.Array
            ? data.GetArrayLength()
            : Child(data, name) is { ValueKind: JsonValueKind.Array } array ? array.GetArrayLength() : 0;

    private static IEnumerable<JsonElement> EnumerateObjects(JsonElement data, params string[] names)
    {
        if (data.ValueKind == JsonValueKind.Array) return data.EnumerateArray();

        foreach (var name in names)
            if (Child(data, name) is { ValueKind: JsonValueKind.Array } array)
                return array.EnumerateArray();

        return data.ValueKind == JsonValueKind.Object ? [data] : [];
    }

    private static readonly IReadOnlyDictionary<string, LambdaExpression> CallSortMap =
        new Dictionary<string, LambdaExpression>
        {
            ["received"] = Key<TelefonchyCall, DateTime>(c => c.ReceivedAtUtc),
            ["started"] = Key<TelefonchyCall, DateTime?>(c => c.StartedAtUtc),
            ["ring"] = Key<TelefonchyCall, DateTime?>(c => c.RingAtUtc),
            ["talk"] = Key<TelefonchyCall, int?>(c => c.TalkSeconds),
            ["wait"] = Key<TelefonchyCall, int?>(c => c.WaitSeconds),
            ["caller"] = Key<TelefonchyCall, string?>(c => c.SourceNumber),
            ["callee"] = Key<TelefonchyCall, string?>(c => c.DestNumber),
            ["match"] = Key<TelefonchyCall, TelefonchyMatchState>(c => c.MatchState),
            ["cuid"] = Key<TelefonchyCall, string>(c => c.Cuid)
        };

    private async Task<TelefonchyCallDetailDto> DetailAsync(TelefonchyCall row, CancellationToken ct)
    {
        var names = await UserNamesAsync(ct);
        var events = await Db.TelefonchyEvents.AsNoTracking()
            .Include(e => e.Contact).Include(e => e.Account)
            .Where(e => e.Cuid == row.Cuid || e.CallRowId == row.Id)
            .OrderByDescending(e => e.ReceivedAtUtc)
            .Take(50)
            .ToListAsync(ct);

        return new TelefonchyCallDetailDto(MapCall(row, names), row.RawJson, row.FileName, row.RecordId,
            row.FileId, row.AnalysisOutcome, row.AnalysisSentiment,
            row.RecordingState == TelefonchyRecordingState.Stored
                ? $"/api/integrations/telefonchy/calls/{row.Id}/recording"
                : null,
            events.Select(MapEvent).ToList());
    }

    private TelefonchyCallDto MapCall(TelefonchyCall c, Dictionary<Guid, string> names)
        => new(c.Id, c.Cuid, c.DirectionRaw, c.StatusRaw, c.SourceNumber, c.DestNumber, c.ExtenNumber,
            c.ExtenName, c.TrunkNumber, c.WaitSeconds, c.TalkSeconds, c.RingAtUtc, c.StartedAtUtc, c.EndedAtUtc,
            c.ProviderNote, c.RecordingState == TelefonchyRecordingState.Stored, c.RecordingState,
            c.RecordingBytes, c.AnalysisState, c.AnalysisStatusRaw, c.AnalysisProgress, c.AnalysisSummary,
            c.Origin, c.MatchState, c.ReceivedAtUtc, c.OwnerId, names.GetValueOrDefault(c.OwnerId, "—"),
            c.LeadId, c.Lead?.FullName, c.AccountId, c.Account?.Name, c.ContactId, c.Contact?.FullName,
            c.OpportunityId, c.Opportunity?.Title, c.CallId);

    private static TelefonchyEventDto MapEvent(TelefonchyEvent e)
        => new(e.Id, e.Kind, e.EventName, e.Cuid, e.SourceNumber, e.DestNumber, e.IvrDigits, e.State, e.Error,
            e.ReceivedAtUtc, e.CallRowId, e.ContactId, e.Contact?.FullName, e.AccountId, e.Account?.Name);

    private static TelefonchyVoicemailDto MapVoicemail(TelefonchyVoicemail v)
        => new(v.Id, v.FileId, v.Cuid, v.SizeBytes, v.ContentType, v.FetchedAtUtc, v.IsHeard, v.HeardAtUtc,
            v.FetchedBy?.DisplayName, $"/api/integrations/telefonchy/voicemails/{v.Id}/content");

    private TelefonchySmartCallDto MapSmartCall(TelefonchySmartCall s, Dictionary<Guid, string> names)
        => new(s.Id, s.RequestId, s.Cuid, s.ServiceId, s.Exten, s.Destination, s.CallStatus, s.FailureReason,
            s.CreatedById, names.GetValueOrDefault(s.CreatedById, "—"), s.CreatedAtUtc, s.UpdatedAtUtc, s.LeadId,
            s.AccountId, s.ContactId);

    private async Task<TelefonchySmartCallDto> MapSmartCallAsync(TelefonchySmartCall s, CancellationToken ct)
        => MapSmartCall(s, await UserNamesAsync(ct));
}
