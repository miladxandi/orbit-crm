using Microsoft.EntityFrameworkCore;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// The only place that writes a <see cref="TelefonchyCall"/> row and the only place that turns one into a
/// CRM call. Webhooks and the sync worker arrive from different directions with different field names, but
/// both must agree on matching, ownership and how a call is logged, so that agreement lives here once.
/// </summary>
public class TelefonchyWriter(OrbitDbContext db, TelefonchyMatcher matcher)
{
    /// <summary>Creates the single settings row on first use, so the webhook works before anyone opens the screen.</summary>
    public async Task<TelefonchySettings> SettingsAsync(CancellationToken ct)
    {
        var settings = await db.TelefonchySettings.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings is not null) return settings;

        settings = new TelefonchySettings
        {
            WebhookSecret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24))
                .ToLowerInvariant(),
            UpdatedAtUtc = DateTime.UtcNow
        };

        db.TelefonchySettings.Add(settings);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return await db.TelefonchySettings.FirstAsync(s => s.Id == 1, ct);
        }

        return settings;
    }

    /// <summary>An unknown zone is a configuration error, not a reason to store times shifted by hours.</summary>
    public static TimeZoneInfo ZoneOf(TelefonchySettings settings)
        => TimeZoneInfo.TryFindSystemTimeZoneById(settings.TimeZoneId, out var zone)
            ? zone
            : throw new DomainRuleException($"منطقه زمانی «{settings.TimeZoneId}» روی این سرور شناخته نیست.");

    public async Task<TelefonchyMatchResult> MatchAsync(string? number, string? exten,
        TelefonchySettings settings, CancellationToken ct)
        => settings.AutoMatchByPhone
            ? await matcher.MatchAsync(number, exten, ct)
            : await ExtensionOnlyAsync(exten, ct);

    public async Task<TelefonchyMatchResult> ExtensionOnlyAsync(string? exten, CancellationToken ct)
    {
        var unmatched = new TelefonchyMatchResult(TelefonchyMatchState.Unmatched, null, null, null, null, null);
        if (exten is null) return unmatched;

        var user = await db.TelefonchyExtensions.Where(x => x.Number == exten && x.UserId != null)
            .Select(x => x.UserId).FirstOrDefaultAsync(ct);

        return user is { } id
            ? new TelefonchyMatchResult(TelefonchyMatchState.MatchedByExtension, null, null, null, null, id)
            : unmatched;
    }

    /// <summary>
    /// Who is accountable for the row: the agent whose extension answered, else the owner of whatever the
    /// number matched, else the configured default, else an administrator. Without one of these the call
    /// cannot be stored, because every row needs an owner for data scope to work.
    /// </summary>
    public async Task<Guid?> ResolveOwnerAsync(string? exten, TelefonchyMatchResult match,
        TelefonchySettings settings, CancellationToken ct)
    {
        if (exten is not null)
        {
            var byExtension = await db.TelefonchyExtensions.Where(x => x.Number == exten && x.UserId != null)
                .Select(x => x.UserId).FirstOrDefaultAsync(ct);
            if (byExtension is { } mapped) return mapped;
        }

        if (match.OwnerId is { } fromCrm) return fromCrm;
        if (settings.DefaultOwnerId is { } fallback) return fallback;

        return await db.Users.Where(u => !u.IsDeleted && u.Role == UserRole.Administrator)
            .OrderBy(u => u.CreatedAtUtc).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
    }

    public async Task<TelefonchyCall?> FindAsync(string? cuid, string? rowId, CancellationToken ct)
    {
        if (cuid is not null)
        {
            var byCuid = await db.TelefonchyCalls.FirstOrDefaultAsync(x => x.Cuid == cuid, ct);
            if (byCuid is not null) return byCuid;
        }

        // A CDR carries only the provider row id; the calls list carries both, so the row can be adopted.
        if (rowId is null) return null;

        var byRow = await db.TelefonchyCalls.FirstOrDefaultAsync(x => x.RowId == rowId, ct);
        if (byRow is not null) return byRow;

        return await db.TelefonchyCalls.FirstOrDefaultAsync(x => x.Cuid == $"row:{rowId}", ct);
    }

    /// <summary>
    /// Manual links beat anything computed, and an empty result never erases a previous match: the ringing
    /// event usually arrives before anyone knows who is calling.
    /// </summary>
    public static void ApplyMatch(TelefonchyCall row, TelefonchyMatchResult match, DateTime now)
    {
        if (row.MatchState is TelefonchyMatchState.Manual or TelefonchyMatchState.Ignored) return;

        row.ContactId ??= match.ContactId;
        row.AccountId ??= match.AccountId;
        row.LeadId ??= match.LeadId;
        row.OpportunityId ??= match.OpportunityId;

        if (match.State != TelefonchyMatchState.Unmatched)
        {
            row.MatchState = match.State;
            row.MatchedAtUtc = now;
        }
    }

    /// <summary>
    /// Creates the CRM call record for a matched call, once. An unmatched call stays in the Telefonchy
    /// history rather than filling the CRM with records nobody can act on.
    /// </summary>
    public async Task<Guid?> LogToCrmAsync(TelefonchyCall row, DateTime now, CancellationToken ct)
    {
        _ = ct;

        if (row.CallId is not null) return row.CallId;
        if (row.ContactId is null && row.AccountId is null && row.LeadId is null) return null;

        var inbound = string.Equals(row.DirectionRaw, "incoming", StringComparison.OrdinalIgnoreCase);
        var label = (inbound ? row.SourceContactName : row.DestContactName) ??
                    (inbound ? row.SourceNumber : row.DestNumber) ?? "شماره ناشناس";

        var talk = row.TalkSeconds ?? 0;
        var answered = talk > 0 || row.IsAnswered;
        var minutes = talk <= 0 ? 0 : (int)Math.Ceiling(talk / 60d);
        var at = row.StartedAtUtc ?? row.RingAtUtc ?? row.ReceivedAtUtc;
        if (at == default) at = now;

        var call = new Call
        {
            Purpose = TelefonchyLimits.Clip(inbound ? $"تماس ورودی از {label}" : $"تماس با {label}",
                TelefonchyLimits.Purpose)!,
            ScheduledAtUtc = at,
            Direction = inbound ? CallDirection.Inbound : CallDirection.Outbound,
            Status = answered ? CallStatus.Completed : CallStatus.Missed,
            Outcome = answered ? CallOutcome.Connected : CallOutcome.NoAnswer,
            DurationMinutes = minutes,
            Notes = BuildNotes(row),
            CompletedAtUtc = answered ? row.EndedAtUtc ?? at : null,
            ReminderSent = true,
            ReminderMinutesBefore = 0,
            LeadId = row.LeadId,
            AccountId = row.AccountId,
            ContactId = row.ContactId,
            OpportunityId = row.OpportunityId,
            OwnerId = row.OwnerId,
            // The instant the call happened, not the instant the webhook landed, so history reads correctly.
            CreatedAtUtc = at
        };

        db.Calls.Add(call);
        db.Activities.Add(Activity.Create(ActivityType.Call,
            inbound ? "تماس ورودی ثبت شد" : "تماس خروجی ثبت شد", at, row.OwnerId, call.Purpose,
            leadId: call.LeadId, accountId: call.AccountId, contactId: call.ContactId,
            opportunityId: call.OpportunityId, callId: call.Id,
            metadata: new
            {
                source = "telefonchy",
                cuid = row.Cuid,
                waitSeconds = row.WaitSeconds,
                talkSeconds = row.TalkSeconds,
                status = row.StatusRaw
            }));

        row.CallId = call.Id;
        return call.Id;
    }

    /// <summary>
    /// Moves a call that is already in the CRM onto whatever record its provider row has since matched. A call
    /// that arrived before the number existed in Orbit is written without a customer, and adding that customer
    /// later has to bring the old call onto the card; the timeline row carries the same links, so it follows.
    /// </summary>
    public async Task<bool> RepointCallAsync(TelefonchyCall row, DateTime now, CancellationToken ct)
    {
        if (row.CallId is not { } callId) return false;

        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == callId, ct);
        if (call is null) return false;

        var moved = false;
        if (call.AccountId is null && row.AccountId is { } account)
        {
            call.AccountId = account;
            moved = true;
        }
        if (call.ContactId is null && row.ContactId is { } contact)
        {
            call.ContactId = contact;
            moved = true;
        }
        if (call.LeadId is null && row.LeadId is { } lead)
        {
            call.LeadId = lead;
            moved = true;
        }
        if (call.OpportunityId is null && row.OpportunityId is { } opportunity)
        {
            call.OpportunityId = opportunity;
            moved = true;
        }

        if (!moved) return false;

        call.UpdatedAtUtc = now;

        foreach (var entry in await db.Activities.Where(a => a.CallId == callId).ToListAsync(ct))
        {
            entry.AccountId ??= call.AccountId;
            entry.ContactId ??= call.ContactId;
            entry.LeadId ??= call.LeadId;
        }

        return true;
    }

    public static string? BuildNotes(TelefonchyCall row)
    {
        var notes = new System.Text.StringBuilder();
        if (!string.IsNullOrWhiteSpace(row.ProviderNote))
            notes.Append(row.ProviderNote.Trim()).Append('\n');

        notes.Append($"ثبت خودکار از تلفنچی — Cuid: {row.Cuid}");
        if (row.TalkSeconds is { } talk && talk > 0) notes.Append($" | گفتگو {talk} ثانیه");
        if (row.WaitSeconds is { } wait && wait > 0) notes.Append($" | انتظار {wait} ثانیه");
        if (!string.IsNullOrWhiteSpace(row.StatusRaw)) notes.Append($" | وضعیت: {row.StatusRaw}");

        return TelefonchyLimits.Clip(notes.ToString(), TelefonchyLimits.Notes);
    }

    /// <summary>
    /// Everything the analysis writes into a CRM record lives under this marker. A refresh replaces the text
    /// from the marker down instead of appending a second summary, and whatever a person typed above it stays.
    /// </summary>
    public const string AnalysisMarker = CallAnalysisText.Marker;

    /// <summary>
    /// Puts the provider's report where the work is read: the call's own note field and one note on the
    /// customer record, so the summary shows on the card without opening the Telefonchy screen.
    /// </summary>
    public async Task<bool> ApplyAnalysisToCallAsync(TelefonchyCall row, DateTime now, CancellationToken ct)
    {
        var section = AnalysisSection(row);
        if (section is null || row.CallId is not { } callId) return false;

        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == callId, ct);
        if (call is null) return false;

        var body = call.Notes ?? string.Empty;
        var cut = body.IndexOf(AnalysisMarker, StringComparison.Ordinal);
        var head = (cut < 0 ? body : body[..cut]).TrimEnd();
        call.Notes = TelefonchyLimits.Clip(head.Length > 0 ? $"{head}\n\n{section}" : section,
            TelefonchyLimits.Notes);
        call.UpdatedAtUtc = now;

        await SyncAnalysisNoteAsync(call, row, section, now, ct);
        return true;
    }

    /// <summary>Null when the provider finished without actually reporting anything worth storing.</summary>
    private static string? AnalysisSection(TelefonchyCall row)
    {
        var lines = new List<string> { AnalysisMarker };
        if (row.AnalysisSummary is { Length: > 0 } summary) lines.Add($"خلاصه: {summary}");
        if (row.AnalysisOutcome is { Length: > 0 } outcome) lines.Add($"پیامد: {outcome}");
        if (row.AnalysisSentiment is { Length: > 0 } sentiment) lines.Add($"لحن: {sentiment}");

        return lines.Count == 1 ? null : string.Join('\n', lines);
    }

    /// <summary>
    /// One note per call, keyed by the Cuid in its first line. A note needs a record to live on, so an
    /// analysis of a call nobody is linked to is only kept on the call itself.
    /// </summary>
    private async Task SyncAnalysisNoteAsync(Call call, TelefonchyCall row, string section, DateTime now,
        CancellationToken ct)
    {
        var tag = $"تحلیل تماس {row.Cuid}";
        var existing = await db.Notes.FirstOrDefaultAsync(n => n.Body.StartsWith(tag), ct);
        if (existing is not null)
        {
            var refreshed = TelefonchyLimits.Clip($"{tag}\n{section}", TelefonchyLimits.NoteBody)!;
            if (existing.Body == refreshed) return;

            existing.Body = refreshed;
            existing.UpdatedAtUtc = now;
            return;
        }

        if (call.LeadId is null && call.AccountId is null && call.ContactId is null && call.OpportunityId is null)
            return;

        var note = new Note
        {
            Body = TelefonchyLimits.Clip($"{tag}\n{section}", TelefonchyLimits.NoteBody)!,
            AuthorId = call.OwnerId,
            LeadId = call.LeadId,
            AccountId = call.AccountId,
            ContactId = call.ContactId,
            OpportunityId = call.OpportunityId
        };

        db.Notes.Add(note);
        db.Activities.Add(Activity.Create(ActivityType.Note, "خلاصهٔ هوشمند تماس ثبت شد", now, call.OwnerId,
            TelefonchyLimits.Clip(section, TelefonchyLimits.Notes), leadId: call.LeadId, accountId: call.AccountId,
            contactId: call.ContactId, opportunityId: call.OpportunityId, callId: call.Id, noteId: note.Id,
            metadata: new { source = "telefonchy", cuid = row.Cuid }));
    }
}

/// <summary>
/// Column widths of the imported rows. A provider that sends something longer than expected must fail the
/// write loudly rather than lose the webhook in a MySQL truncation.
/// </summary>
public static class TelefonchyLimits
{
    public const int Cuid = 64;
    public const int RowId = 64;
    public const int ObjectId = 64;
    public const int ServiceId = 128;
    public const int ServerNode = 32;
    public const int Direction = 16;
    public const int Status = 32;
    public const int PhoneNumber = 32;
    public const int Exten = 32;
    public const int Name = 160;
    public const int NoteText = 1000;
    public const int FileId = 64;
    public const int Ids = 128;
    public const int Purpose = 200;
    public const int Notes = 4000;
    public const int NoteBody = 8000;
    public const int Error = 1000;

    /// <summary>Trimmed, null when empty, and never longer than the column it lands in.</summary>
    public static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    /// <summary>A field is only a value when the provider actually filled it in.</summary>
    public static string? Real(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        return trimmed is "false" or "true" or "null" or "-" ? null : trimmed;
    }
}
