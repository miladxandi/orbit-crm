using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using static Orbit.Infrastructure.Services.TelefonchyGateway;
using static Orbit.Infrastructure.Services.TelefonchyLimits;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// The pull side of the integration: what the webhooks did not deliver gets fetched here. Nothing in this
/// class depends on a signed-in user, so the background worker and the manual "sync now" button run exactly
/// the same code. Audio lands outside the database, keyed by the provider's own file id, so a re-fetch
/// replaces a file rather than duplicating it.
/// </summary>
public class TelefonchySync(OrbitDbContext db, IConfiguration config, ITelefonchyGateway gateway,
    TelefonchyWriter writer)
{
    private static readonly TimeSpan JsonTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AudioTimeout = TimeSpan.FromSeconds(90);
    private const long MaxAudioBytes = 60L * 1024 * 1024;

    /// <summary>Provider pages are 25 rows; ten pages is a bounded catch-up that cannot run away.</summary>
    private const int MaxSyncPages = 10;

    private const int RecordingsPerPass = 20;
    private const int AnalysisPerPass = 10;

    /// <summary>Requests share the same 60 req/min token as the polls and the audio, so they stay small.</summary>
    private const int AnalysisRequestPerPass = 8;

    /// <summary>Shorter than this, and there is no conversation worth an analysis.</summary>
    private const int AutoAnalysisMinSeconds = 30;

    /// <summary>Give the provider a minute to finish analysing before asking again.</summary>
    private static readonly TimeSpan AnalysisCooldown = TimeSpan.FromMinutes(1);

    /// <summary>Rows per reconciliation pass, so a long unmatched history cannot make a tick run away.</summary>
    private const int BackfillPerPass = 60;

    /// <summary>Older than this and an unclaimed number is a stranger, not a customer waiting to be linked.</summary>
    private static readonly TimeSpan BackfillWindow = TimeSpan.FromDays(120);

    // ---------------------------------------------------------------- scheduled pass

    /// <summary>
    /// One worker tick: whatever is due per the stored schedule. Returns the number of call rows written so
    /// the host can log that a pass did something.
    /// </summary>
    public async Task<int> PullDueAsync(CancellationToken ct)
    {
        var settings = await writer.SettingsAsync(ct);
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Token) ||
            string.IsNullOrWhiteSpace(settings.ServiceId))
            return 0;

        var now = DateTime.UtcNow;
        var interval = TimeSpan.FromMinutes(Math.Clamp(settings.SyncIntervalMinutes, 1, 1440));

        var callsDue = settings.LastCallSyncAtUtc is null || now - settings.LastCallSyncAtUtc >= interval;
        var directoryDue = settings.LastOperatorSyncAtUtc is null ||
                           now - settings.LastOperatorSyncAtUtc >= interval;

        var written = 0;
        string? error = null;

        try
        {
            if (callsDue)
            {
                var result = await PullCallsAsync(ct);
                written += result.Created + result.Updated;
                error = result.Error;
            }

            if (directoryDue) await PullDirectoryAsync(ct);
        }
        catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException or TaskCanceledException)
        {
            error = ex.Message;
        }

        if (error is not null) await FailAsync(settings, error, ct);
        return written;
    }

    // ---------------------------------------------------------------- calls

    public async Task<TelefonchySyncResultDto> PullCallsAsync(CancellationToken ct)
    {
        var settings = await writer.SettingsAsync(ct);
        var serviceId = settings.ServiceId
                        ?? throw new DomainRuleException("در تنظیمات تلفنچی، سرویس مورد نظر را انتخاب کنید.");

        var zone = TelefonchyWriter.ZoneOf(settings);
        var cred = Cred(settings, JsonTimeout);
        var now = DateTime.UtcNow;

        // A little overlap is deliberate: the provider's Jalali day boundaries are wall-clock, ours are UTC.
        var since = settings.LastCallSyncAtUtc ?? now.AddDays(-7);

        var fetched = 0;
        var created = 0;
        var updated = 0;
        var matched = 0;
        var logged = 0;
        var pages = 0;
        string? error = null;

        for (var page = 1; page <= MaxSyncPages; page++)
        {
            JsonElement data;
            try
            {
                data = await gateway.GetAsync(cred, "calls",
                [
                    ("service_id", serviceId),
                    ("date_from", TelefonchyTime.JalaliFilter(since, zone)),
                    ("date_to", TelefonchyTime.JalaliFilter(now, zone)),
                    ("sort", "DESC"),
                    ("page", page.ToString(CultureInfo.InvariantCulture))
                ], ct);
            }
            catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException or TaskCanceledException)
            {
                error = ex.Message;
                break;
            }

            if (Child(data, "calls") is not { ValueKind: JsonValueKind.Array } rows) break;

            pages++;
            fetched += rows.GetArrayLength();

            foreach (var item in rows.EnumerateArray())
            {
                var outcome = await ApplyProviderRowAsync(item, settings, zone, now, ct);
                if (outcome.Created) created++;
                else updated++;
                if (outcome.Matched) matched++;
                if (outcome.Logged) logged++;
            }

            // The provider paginates with page + paginator.next and documents no per-page override.
            var next = Child(data, "paginator") is { } pager ? Number(pager, "next") : null;
            if (next is null || next.Value <= page) break;
        }

        await db.SaveChangesAsync(ct);

        // Whatever the provider call could not have matched, because the number was not in Orbit yet.
        var backfilled = error is null ? await BackfillUnlinkedAsync(settings, now, ct) : 0;

        var recordings = settings.FetchRecordings && error is null
            ? await FetchPendingRecordingsAsync(settings, cred, ct)
            : 0;

        var analysis = error is null ? await RefreshPendingAnalysisAsync(settings, cred, ct) : 0;

        settings.LastError = error is null ? null : Clip(error, Error);
        if (error is null) settings.LastCallSyncAtUtc = now;
        settings.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);

        return new TelefonchySyncResultDto(fetched, created, updated, matched + analysis, logged, recordings,
            pages, error, backfilled);
    }

    /// <summary>
    /// Re-reads, without touching the provider, the rows that are stored but never reached a customer card: a
    /// call that came in before the number was saved in Orbit, and a call whose contact has only since been
    /// linked to a customer. The scheduled pull only asks for calls newer than the last pass, so an old row is
    /// otherwise never looked at again and the call stays off the card for good.
    /// </summary>
    private async Task<int> BackfillUnlinkedAsync(TelefonchySettings settings, DateTime now, CancellationToken ct)
    {
        if (!settings.AutoLogCalls) return 0;

        var since = now - BackfillWindow;
        var rows = await db.TelefonchyCalls
            .Where(x => x.ReceivedAtUtc >= since
                        && x.MatchState != TelefonchyMatchState.Ignored
                        && x.MatchState != TelefonchyMatchState.Manual
                        && (x.CallId == null || x.AccountId == null))
            // Newest first: an ancient wrong number is never going to match, and it must not starve the pass.
            .OrderByDescending(x => x.ReceivedAtUtc)
            .Take(BackfillPerPass)
            .ToListAsync(ct);

        var touched = 0;
        foreach (var row in rows)
        {
            var inbound = string.Equals(row.DirectionRaw, "incoming", StringComparison.OrdinalIgnoreCase);
            var number = inbound ? row.SourceNumber ?? row.DestNumber : row.DestNumber ?? row.SourceNumber;

            var match = await writer.MatchAsync(number, row.ExtenNumber, settings, ct);
            TelefonchyWriter.ApplyMatch(row, match, now);

            if (row.CallId is null)
            {
                if (await writer.LogToCrmAsync(row, now, ct) is null) continue;

                // The report on a call that finished before the customer existed still belongs on its card.
                if (row.AnalysisState == TelefonchyAnalysisState.Completed)
                    await writer.ApplyAnalysisToCallAsync(row, now, ct);
            }
            else if (!await writer.RepointCallAsync(row, now, ct)) continue;

            row.UpdatedAtUtc = now;
            touched++;
        }

        return touched;
    }

    // ---------------------------------------------------------------- directory

    public async Task<TelefonchySyncResultDto> PullDirectoryAsync(CancellationToken ct)
    {
        var settings = await writer.SettingsAsync(ct);
        var cred = Cred(settings, JsonTimeout);
        var now = DateTime.UtcNow;

        var services = await gateway.GetAsync(cred, "services", null, ct);
        var lines = 0;
        var extensions = 0;

        // Either one service object or an array of them, depending on the route version.
        foreach (var service in EnumerateObjects(services, "services"))
        {
            var serviceId = Clip(Real(IdOf(service, "service_id")) ?? settings.ServiceId, ServiceId);
            if (serviceId is null) continue;

            foreach (var trunk in ChildrenOf(service, "trunks").Concat(ChildrenOf(service, "trunk")))
            {
                var number = Clip(Real(IdOf(trunk, "number", "caller_id")), PhoneNumber);
                if (number is null) continue;

                var line = await db.TelefonchyLines.FirstOrDefaultAsync(
                    l => l.ServiceId == serviceId && l.Number == number, ct);

                if (line is null)
                {
                    line = new TelefonchyLine { ServiceId = serviceId, Number = number };
                    db.TelefonchyLines.Add(line);
                }

                line.TrunkId = Clip(Real(IdOf(trunk, "id")), Ids) ?? line.TrunkId;
                if (Child(trunk, "credit") is { } credit)
                {
                    line.CreditValue = AsLong(credit.ValueKind == JsonValueKind.Object
                        ? Child(credit, "value") ?? credit
                        : credit);
                    line.CreditExpiresAt = Clip(
                        credit.ValueKind == JsonValueKind.Object ? Text(credit, "expired_at") : null, 32)
                                           ?? line.CreditExpiresAt;
                }

                line.RefreshedAtUtc = now;
                lines++;
            }

            foreach (var exten in ChildrenOf(service, "extens").Concat(ChildrenOf(service, "extensions")))
            {
                var number = Clip(Real(IdOf(exten, "number", "exten", "id")), Exten);
                if (number is null) continue;

                // The user mapping is ours, so a refresh never drops it.
                var row = await db.TelefonchyExtensions.FirstOrDefaultAsync(
                    e => e.ServiceId == serviceId && e.Number == number, ct);

                if (row is null)
                {
                    row = new TelefonchyExtension { ServiceId = serviceId, Number = number };
                    db.TelefonchyExtensions.Add(row);
                }

                row.Name = Clip(Real(Text(exten, "name")), Name) ?? row.Name;
                row.RefreshedAtUtc = now;
                extensions++;
            }
        }

        var operators = await SyncOperatorsAsync(settings, cred, now, ct);

        settings.LastOperatorSyncAtUtc = now;
        settings.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);

        return new TelefonchySyncResultDto(lines + extensions, lines, extensions, operators, 0, 0, 1,
            settings.LastError);
    }

    // ---------------------------------------------------------------- audio

    /// <summary>Downloads one call recording and records where it was put.</summary>
    public async Task PullRecordingAsync(TelefonchyCall row, TelefonchySettings settings, CancellationToken ct)
    {
        if (row.FileId is null)
            throw new DomainRuleException("تلفنچی برای این تماس فایل صوتی‌ای گزارش نکرده است.");

        var cred = Cred(settings, AudioTimeout);
        try
        {
            var file = await gateway.GetFileAsync(cred, "calls/record",
                [("file_id", row.FileId), ("cuid", row.Cuid)], MaxAudioBytes, ct);
            await StoreRecordingAsync(row, file, ct);
        }
        catch (TelefonchyApiException ex) when (ex.Code is 404 or 402)
        {
            row.RecordingState = TelefonchyRecordingState.NotAvailable;
            row.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            throw new DomainRuleException("فایل صوتی این تماس روی سرور تلفنچی موجود نیست.");
        }
    }

    /// <summary>Fetches one voicemail by the file id the provider reported; the only way these appear at all.</summary>
    public async Task<TelefonchyVoicemail> PullVoicemailAsync(string fileId, TelefonchySettings settings,
        Guid? actorId, CancellationToken ct)
    {
        var wanted = Clip(fileId, FileId) ?? throw new DomainRuleException("شناسه فایل صوتی داده نشده است.");

        var row = await db.TelefonchyVoicemails.FirstOrDefaultAsync(v => v.FileId == wanted, ct);
        if (row is not null && row.StoragePath.Length > 0 && File.Exists(StoredPath(row.StoragePath)))
            return row;

        var cred = Cred(settings, AudioTimeout);
        var file = await gateway.GetFileAsync(cred, "calls/voicemail/voice", [("file_id", wanted)],
            MaxAudioBytes, ct);

        var relative = await WriteAudioAsync(file, "voicemail", wanted, ct);

        if (row is null)
        {
            row = new TelefonchyVoicemail { FileId = wanted };
            db.TelefonchyVoicemails.Add(row);
        }

        row.StoragePath = relative;
        row.ContentType = file.ContentType;
        row.SizeBytes = file.Length ?? 0;
        row.FetchedAtUtc = DateTime.UtcNow;
        row.FetchedById = actorId ?? row.FetchedById;

        await db.SaveChangesAsync(ct);
        return row;
    }

    /// <summary>Turns a stored relative path into a real one, refusing anything outside the folder.</summary>
    public string StoredPath(string relative)
    {
        var root = StorageRoot();
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new DomainRuleException("مسیر فایل صوتی نامعتبر است.");

        return full;
    }

    // ---------------------------------------------------------------- internals

    private TelefonchyCredentials Cred(TelefonchySettings settings, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(settings.Token))
            throw new DomainRuleException("توکن وب‌سرویس تلفنچی تنظیم نشده است.");

        return new TelefonchyCredentials(settings.BaseUrl, settings.Token, timeout);
    }

    private async Task FailAsync(TelefonchySettings settings, string error, CancellationToken ct)
    {
        settings.LastError = Clip(error, Error);
        settings.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task<(bool Created, bool Matched, bool Logged)> ApplyProviderRowAsync(JsonElement item,
        TelefonchySettings settings, TimeZoneInfo zone, DateTime now, CancellationToken ct)
    {
        var cuid = Real(FirstOf(item, "cuid", "unique_id"));
        var rowId = Real(IdOf(item, "call_id", "id"));
        if (cuid is null && rowId is null) return (false, false, false);

        var exten = Real(IdOf(item, "exten", "exten_id", "number", "id"));
        var caller = Real(FirstOf(item, "call_source", "src", "caller"));
        var callee = Real(FirstOf(item, "call_dest", "dst", "callee"));
        var direction = Real(FirstOf(item, "type", "direction"));
        var inbound = string.Equals(direction, "incoming", StringComparison.OrdinalIgnoreCase);
        var status = Real(FirstOf(item, "status", "call_status"));
        var wait = Number(item, "time_wait") ?? 0;
        var talk = Number(item, "time_talk") ?? 0;

        var rangAt = TelefonchyTime.GregorianToUtc(FirstOf(item, "created_at", "date", "start_date"), zone) ??
                     TelefonchyTime.JalaliToUtc(FirstOf(item, "created_at", "date", "start_date"), zone);
        var endedAt = TelefonchyTime.GregorianToUtc(FirstOf(item, "ended_at", "end_date"), zone) ??
                      TelefonchyTime.JalaliToUtc(FirstOf(item, "ended_at", "end_date"), zone);

        var match = await writer.MatchAsync(inbound ? caller : callee, exten, settings, ct);
        var existing = await writer.FindAsync(cuid, rowId, ct);
        var isNew = existing is null;

        var row = existing ?? new TelefonchyCall
        {
            Cuid = Clip(cuid ?? $"row:{rowId}", Cuid)!,
            Origin = TelefonchyCallOrigin.Api,
            ReceivedAtUtc = now,
            OwnerId = await writer.ResolveOwnerAsync(exten, match, settings, ct) ?? Guid.Empty
        };

        // A row nobody owns is invisible to everyone, so it is better left unwritten.
        if (isNew && row.OwnerId == Guid.Empty) return (false, false, false);

        var serviceId = Clip(Real(IdOf(item, "service_id")) ?? settings.ServiceId, ServiceId);
        row.RowId ??= Clip(rowId, RowId);
        row.ObjectId ??= Clip(Real(IdOf(item, "object_id")), ObjectId);
        row.ServiceId ??= serviceId;

        // A row that first arrived as a CDR had no cuid; adopt the real one now that we have it.
        if (cuid is not null && row.Cuid.StartsWith("row:", StringComparison.Ordinal)) row.Cuid = cuid;

        row.DirectionRaw = Clip(direction ?? row.DirectionRaw, Direction);
        row.StatusRaw = Clip(status ?? row.StatusRaw, Status);
        row.SourceNumber = Clip(caller ?? row.SourceNumber, PhoneNumber);
        row.DestNumber = Clip(callee ?? row.DestNumber, PhoneNumber);
        row.TrunkNumber = Clip(Real(IdOf(item, "trunk", "number", "id")) ?? row.TrunkNumber, PhoneNumber);
        row.TrunkId ??= Clip(Real(IdOf(item, "trunk_id")), Ids);
        row.ExtenNumber = Clip(exten ?? row.ExtenNumber, Exten);
        row.ExtenName = Clip(Real(FirstOf(item, "exten_name", "name")) ?? row.ExtenName, Name);
        row.ProviderNote = Clip(Real(FirstOf(item, "note", "comment")) ?? row.ProviderNote, NoteText);
        row.WaitSeconds = wait > 0 ? wait : row.WaitSeconds;
        row.TalkSeconds = talk > 0 ? talk : row.TalkSeconds;
        row.FileId = Clip(FileIdOf(item, "file_id") ?? row.FileId, FileId);
        row.RecordId = Clip(FileIdOf(item, "record_id") ?? row.RecordId, FileId);
        row.FileName = Clip(Real(FirstOf(item, "file_record", "file_name")) ?? row.FileName, 255);
        row.SourceContactName = Clip(NameOf(item, "contact", "call_source") ?? row.SourceContactName, Name);
        row.DestContactName = Clip(NameOf(item, "contact", "call_dest") ?? row.DestContactName, Name);
        row.RingAtUtc ??= rangAt;
        row.StartedAtUtc ??= rangAt is { } start && wait > 0 ? start.AddSeconds(wait) : rangAt;
        row.EndedAtUtc = endedAt ?? row.EndedAtUtc;
        row.RawJson = item.GetRawText();
        row.UpdatedAtUtc = now;

        if (isNew) db.TelefonchyCalls.Add(row);

        var wasMatched = row.MatchState != TelefonchyMatchState.Unmatched;
        TelefonchyWriter.ApplyMatch(row, match, now);

        var logged = settings.AutoLogCalls && row.CallId is null &&
                     await writer.LogToCrmAsync(row, now, ct) is not null;

        // A report that finished before the call was matched still belongs on the record it now links to.
        if (logged && row.AnalysisState == TelefonchyAnalysisState.Completed)
            await writer.ApplyAnalysisToCallAsync(row, now, ct);

        return (isNew, !wasMatched && row.MatchState != TelefonchyMatchState.Unmatched, logged);
    }

    private async Task<int> FetchPendingRecordingsAsync(TelefonchySettings settings,
        TelefonchyCredentials cred, CancellationToken ct)
    {
        var pending = await db.TelefonchyCalls
            .Where(c => c.FileId != null && c.RecordingState == TelefonchyRecordingState.None)
            .OrderByDescending(c => c.ReceivedAtUtc)
            .Take(RecordingsPerPass)
            .ToListAsync(ct);

        var saved = 0;
        foreach (var row in pending)
        {
            if (row.FileId is null || row.RecordingState != TelefonchyRecordingState.None) continue;

            try
            {
                var file = await gateway.GetFileAsync(cred, "calls/record",
                    [("file_id", row.FileId), ("cuid", row.Cuid)], MaxAudioBytes, ct);
                await StoreRecordingAsync(row, file, ct);
                saved++;
            }
            catch (TelefonchyApiException ex) when (ex.IsRateLimited)
            {
                // Quota is shared with everything else on the token: leave the rest for the next pass.
                settings.LastError = Clip("سقف درخواست صدای تلفنچی پر شد؛ ادامه در نوبت بعد.", Error);
                break;
            }
            catch (TelefonchyApiException ex) when (ex.Code is 404 or 402)
            {
                row.RecordingState = TelefonchyRecordingState.NotAvailable;
                row.UpdatedAtUtc = DateTime.UtcNow;
            }
            catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException
                or TaskCanceledException or IOException)
            {
                row.RecordingState = TelefonchyRecordingState.Failed;
                settings.LastError = Clip(ex.Message, Error);
                break;
            }
        }

        return saved;
    }

    /// <summary>The provider analyses asynchronously, so a finished report is picked up on a later pass.</summary>
    private async Task<int> RefreshPendingAnalysisAsync(TelefonchySettings settings,
        TelefonchyCredentials cred, CancellationToken ct)
    {
        await RequestDueAnalysisAsync(settings, cred, ct);

        var now = DateTime.UtcNow;
        var pending = await db.TelefonchyCalls
            .Where(c => (c.AnalysisState == TelefonchyAnalysisState.Requested ||
                         c.AnalysisState == TelefonchyAnalysisState.Running) &&
                        (c.AnalysisRequestedAtUtc == null || c.AnalysisRequestedAtUtc <= now - AnalysisCooldown))
            .OrderByDescending(c => c.AnalysisRequestedAtUtc)
            .Take(AnalysisPerPass)
            .ToListAsync(ct);

        var done = 0;
        foreach (var row in pending)
        {
            try
            {
                var data = await gateway.GetAsync(cred, "calls/analysis/show",
                    [("service_id", row.ServiceId ?? settings.ServiceId ?? string.Empty), ("cuid", row.Cuid)], ct);
                ApplyAnalysis(row, data, DateTime.UtcNow);
                if (row.AnalysisState is TelefonchyAnalysisState.Completed or TelefonchyAnalysisState.Failed) done++;
                if (row.AnalysisState == TelefonchyAnalysisState.Completed)
                    await writer.ApplyAnalysisToCallAsync(row, DateTime.UtcNow, ct);
            }
            catch (TelefonchyApiException ex) when (ex.IsRateLimited)
            {
                break;
            }
            catch (TelefonchyApiException ex) when (ex.Code is 404 or 402)
            {
                row.AnalysisState = TelefonchyAnalysisState.None;
                row.UpdatedAtUtc = DateTime.UtcNow;
            }
        }

        await db.SaveChangesAsync(ct);
        return done;
    }

    /// <summary>
    /// Nothing else asks the provider for a report, so without this pass the summary would never exist on a
    /// customer card. A call is requested once: the timestamp is stamped even when the provider refuses, so a
    /// call with no audio is not retried against the shared quota on every pass.
    /// </summary>
    private async Task<int> RequestDueAnalysisAsync(TelefonchySettings settings, TelefonchyCredentials cred,
        CancellationToken ct)
    {
        if (!settings.AutoAnalysis) return 0;

        var minSeconds = Math.Max(1, config.GetValue("Orbit:Integrations:Telefonchy:AutoAnalysisMinSeconds",
            AutoAnalysisMinSeconds));

        var due = await db.TelefonchyCalls
            .Where(c => c.AnalysisState == TelefonchyAnalysisState.None && c.AnalysisRequestedAtUtc == null &&
                        c.CallId != null && (c.FileId != null || c.RecordId != null) &&
                        c.TalkSeconds >= minSeconds)
            .OrderBy(c => c.RingAtUtc ?? c.ReceivedAtUtc)
            .Take(AnalysisRequestPerPass)
            .ToListAsync(ct);

        var requested = 0;
        foreach (var row in due)
        {
            try
            {
                var data = await gateway.PostAsync(cred, "calls/analysis/request",
                    new { service_id = row.ServiceId ?? settings.ServiceId ?? string.Empty, cuid = row.Cuid }, ct);

                var now = DateTime.UtcNow;
                row.AnalysisState = TelefonchyAnalysisState.Requested;
                row.AnalysisStatusRaw = Clip(FirstOf(data, "analysis_status", "status"), Status) ??
                                        row.AnalysisStatusRaw;
                row.AnalysisRequestedAtUtc = now;
                row.UpdatedAtUtc = now;
                requested++;
            }
            catch (TelefonchyApiException ex) when (ex.IsRateLimited)
            {
                break;
            }
            catch (TelefonchyApiException ex) when (ex.Code is 404 or 402)
            {
                row.AnalysisRequestedAtUtc = DateTime.UtcNow;
                row.UpdatedAtUtc = DateTime.UtcNow;
            }
        }

        if (requested > 0) await db.SaveChangesAsync(ct);
        return requested;
    }

    private async Task<int> SyncOperatorsAsync(TelefonchySettings settings, TelefonchyCredentials cred,
        DateTime now, CancellationToken ct)
    {
        if (settings.ServiceId is not { Length: > 0 } serviceId) return 0;

        JsonElement data;
        try
        {
            data = await gateway.GetAsync(cred, "operators/status", [("service_id", serviceId)], ct);
        }
        catch (Exception ex) when (ex is TelefonchyApiException or HttpRequestException or TaskCanceledException)
        {
            settings.LastError = Clip(ex.Message, Error);
            return 0;
        }

        var zone = TelefonchyWriter.ZoneOf(settings);
        var rows = await db.TelefonchyOperators.Where(o => o.ServiceId == serviceId).ToListAsync(ct);
        var byExten = rows.GroupBy(o => o.Exten)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.RefreshedAtUtc).First(),
                StringComparer.Ordinal);

        var count = 0;
        foreach (var item in OperatorItems(data))
        {
            var exten = Clip(Real(FirstOf(item, "exten", "number", "id")), Exten);
            if (exten is null) continue;

            if (!byExten.TryGetValue(exten, out var row))
            {
                row = new TelefonchyOperator { ServiceId = serviceId, Exten = exten };
                db.TelefonchyOperators.Add(row);
                byExten[exten] = row;
            }

            row.Name = Clip(Real(Text(item, "name")), Name) ?? row.Name;
            row.State = Clip(Real(Text(item, "state")), Status) ?? "Unknown";
            row.StateLabel = Clip(Real(Text(item, "state_label")), 64) ?? row.StateLabel;
            row.IsOnline = AsBool(Child(item, "is_online") ?? default) ??
                           !string.Equals(row.State, "Unavailable", StringComparison.OrdinalIgnoreCase);

            var statedAt = TelefonchyTime.ParseIso(Text(item, "stated_at")) ??
                           TelefonchyTime.GregorianToUtc(Text(item, "stated_at"), zone) ??
                           TelefonchyTime.JalaliToUtc(Text(item, "jalali_stated_at"), zone);
            row.StateChangedAtUtc = statedAt ?? row.StateChangedAtUtc;
            row.RefreshedAtUtc = now;
            count++;
        }

        return count;
    }

    private async Task StoreRecordingAsync(TelefonchyCall row, TelefonchyFile file, CancellationToken ct)
    {
        row.RecordingPath = await WriteAudioAsync(file, "calls", row.Cuid, ct);
        row.RecordingContentType = file.ContentType;
        row.RecordingBytes = file.Length ?? 0;
        row.RecordingFetchedAtUtc = DateTime.UtcNow;
        row.RecordingState = TelefonchyRecordingState.Stored;
        row.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task<string> WriteAudioAsync(TelefonchyFile audio, string folder, string name,
        CancellationToken ct)
    {
        var month = DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var dir = Path.Combine(StorageRoot(), folder, month);
        Directory.CreateDirectory(dir);

        // The provider id becomes the filename, so a re-fetch replaces the same file instead of piling up.
        var safe = new string(name.Where(char.IsLetterOrDigit).ToArray());
        if (safe.Length == 0) safe = Guid.NewGuid().ToString("N");
        if (safe.Length > 64) safe = safe[..64];

        var fileName = safe + ExtensionOf(audio.ContentType);
        var full = Path.Combine(dir, fileName);

        await using (var target = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None, 81920,
                         FileOptions.Asynchronous))
        await using (audio.Content)
        {
            await audio.Content.CopyToAsync(target, ct);
        }

        return Path.Combine(folder, month, fileName);
    }

    /// <summary>Extension follows the media type the provider answered with, not what the URL hinted at.</summary>
    private static string ExtensionOf(string contentType)
        => contentType.Contains("wav", StringComparison.OrdinalIgnoreCase) ? ".wav"
            : contentType.Contains("ogg", StringComparison.OrdinalIgnoreCase) ? ".ogg"
            : contentType.Contains("mp4", StringComparison.OrdinalIgnoreCase) ? ".m4a"
            : ".mp3";

    private string StorageRoot()
    {
        var configured = config["Orbit:Storage:Telefonchy"];
        var root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "storage", "telefonchy")
            : configured;

        Directory.CreateDirectory(root);
        return Path.GetFullPath(root);
    }

    /// <summary>The provider returns the operator list under several names depending on the route version.</summary>
    private static IEnumerable<JsonElement> OperatorItems(JsonElement data)
    {
        foreach (var name in new[] { "items", "operators", "status", "data" })
            if (Child(data, name) is { ValueKind: JsonValueKind.Array } array) return array.EnumerateArray();

        return EnumerateObjects(data, "items");
    }

    private static IEnumerable<JsonElement> EnumerateObjects(JsonElement data, params string[] names)
    {
        if (data.ValueKind == JsonValueKind.Array) return data.EnumerateArray();

        foreach (var name in names)
            if (Child(data, name) is { ValueKind: JsonValueKind.Array } array)
                return array.EnumerateArray();

        return data.ValueKind == JsonValueKind.Object ? [data] : [];
    }

    private static IEnumerable<JsonElement> ChildrenOf(JsonElement parent, string name)
        => Child(parent, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>
    /// The analysis body is kept whole because its shape is the provider's own report; the columns only
    /// carry what the screen headlines.
    /// </summary>
    public static void ApplyAnalysis(TelefonchyCall row, JsonElement data, DateTime now)
    {
        var status = Real(FirstOf(data, "analysis_status", "status")) ?? row.AnalysisStatusRaw;
        row.AnalysisStatusRaw = Clip(status, Status);
        row.AnalysisProgress = Number(data, "progress") ?? row.AnalysisProgress;
        row.AnalysisSummary = Clip(Real(Text(data, "summary")), 2000) ?? row.AnalysisSummary;
        row.AnalysisOutcome = Clip(Real(Text(data, "outcome")), 500) ?? row.AnalysisOutcome;
        row.AnalysisSentiment = Clip(Real(FirstOf(data, "customer_sentiment", "sentiment")), 1000) ??
                                row.AnalysisSentiment;
        row.AnalysisJson = data.GetRawText();
        row.UpdatedAtUtc = now;

        row.AnalysisState = status?.ToLowerInvariant() switch
        {
            "completed" => TelefonchyAnalysisState.Completed,
            "failed" => TelefonchyAnalysisState.Failed,
            "requesting" => TelefonchyAnalysisState.Requested,
            "queued" or "transcribing" or "analyzing" or "reconciling" or "running" =>
                TelefonchyAnalysisState.Running,
            _ => row.AnalysisState
        };

        if (row.AnalysisState == TelefonchyAnalysisState.Completed) row.AnalysisCompletedAtUtc = now;
    }
}
