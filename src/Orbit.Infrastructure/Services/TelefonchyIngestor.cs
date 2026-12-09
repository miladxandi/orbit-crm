using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using static Orbit.Infrastructure.Services.TelefonchyGateway;
using static Orbit.Infrastructure.Services.TelefonchyLimits;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Turns a delivered webhook into rows. Telefonchy gives the event route no signing header and the CDR and
/// IVR routes no secret at all, so this class assumes nothing about who called it: the URL secret is checked
/// by the controller, and everything here is built to be repeatable, because the provider documents no
/// retry policy and a duplicate delivery has to be harmless.
/// </summary>
public class TelefonchyIngestor(OrbitDbContext db, TelefonchyWriter writer) : ITelefonchyIngestor
{
    private const int MaxPayload = 40_000;

    public async Task<TelefonchyIngestResultDto> IngestAsync(TelefonchyEventKind kind, string payloadJson,
        string? remoteIp, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            throw new DomainRuleException("بدنه وب‌هوک خالی است.");

        if (payloadJson.Length > MaxPayload)
            throw new DomainRuleException("بدنه وب‌هوک از سقف مجاز بلندتر است.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            throw new DomainRuleException("بدنه وب‌هوک تلفنچی JSON معتبر نیست.");
        }

        using (document)
        {
            var root = document.RootElement;
            var settings = await writer.SettingsAsync(ct);
            var now = DateTime.UtcNow;
            kind = DetectKind(kind, root);

            var identity = ReadIdentity(kind, root, payloadJson);
            var seen = await AlreadySeenAsync(identity.DedupeKey, ct);
            if (seen is not null) return seen;

            var entry = new TelefonchyEvent
            {
                Kind = kind,
                DedupeKey = identity.DedupeKey,
                EventName = Clip(identity.EventName, 32),
                Cuid = Clip(identity.Cuid, Cuid),
                SourceNumber = Clip(identity.Source, PhoneNumber),
                DestNumber = Clip(identity.Dest, PhoneNumber),
                IvrDigits = Clip(identity.Digits, 64),
                PayloadJson = payloadJson,
                ReceivedAtUtc = now,
                State = TelefonchyEventState.Received,
                RemoteIp = Clip(remoteIp, 64)
            };

            string? detail;

            if (kind == TelefonchyEventKind.Unknown)
            {
                entry.State = TelefonchyEventState.Ignored;
                entry.Error = "ساختار وب‌هوک با هیچ مسیر شناخته‌شده تلفنچی هم‌خوان نبود؛ فقط بایگانی شد.";
                detail = entry.Error;
            }
            else
            {
                try
                {
                    detail = kind switch
                    {
                        TelefonchyEventKind.Cdr => await ApplyCdrAsync(root, entry, settings, now, ct),
                        TelefonchyEventKind.CallEvent => await ApplyEventAsync(root, entry, settings, now, ct),
                        _ => await ApplyIvrAsync(root, entry, ct)
                    };
                    entry.State = TelefonchyEventState.Processed;
                }
                catch (DomainRuleException ex)
                {
                    entry.State = TelefonchyEventState.Failed;
                    entry.Error = Clip(ex.Message, Error);
                    detail = ex.Message;
                }
            }

            settings.LastWebhookAtUtc = now;
            settings.UpdatedAtUtc = now;
            settings.LastError = entry.State == TelefonchyEventState.Failed ? entry.Error : null;

            db.TelefonchyEvents.Add(entry);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Two deliveries of the same event racing on the unique key: the loser is a duplicate.
                db.ChangeTracker.Clear();
                var raced = await AlreadySeenAsync(identity.DedupeKey, ct);
                if (raced is not null) return raced;
                throw;
            }

            return new TelefonchyIngestResultDto(entry.Id, false, kind, entry.State, entry.Cuid,
                entry.CallRowId, entry.ContactId, entry.AccountId, detail);
        }
    }

    /// <summary>
    /// The route a webhook was configured for is only a hint. The CDR body wraps everything in
    /// <c>data</c>, the IVR body has a <c>data</c> that is a digit string, and the event body is flat, so the
    /// shape decides.
    /// </summary>
    private static TelefonchyEventKind DetectKind(TelefonchyEventKind declared, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return TelefonchyEventKind.Unknown;

        if (string.Equals(Text(root, "route"), "cdr", StringComparison.OrdinalIgnoreCase))
            return TelefonchyEventKind.Cdr;

        if (Child(root, "data") is { } data && data.ValueKind == JsonValueKind.String)
            return TelefonchyEventKind.IvrInput;

        if (Text(root, "event") is not null || Text(root, "events_hook") is not null)
            return TelefonchyEventKind.CallEvent;

        if (Child(root, "data") is { ValueKind: JsonValueKind.Object } body && Text(body, "call_id") is not null)
            return TelefonchyEventKind.Cdr;

        return declared;
    }

    private sealed record Identity(string DedupeKey, string? EventName, string? Cuid, string? Source,
        string? Dest, string? Digits);

    private static Identity ReadIdentity(TelefonchyEventKind kind, JsonElement root, string payloadJson)
    {
        var hash = TelefonchyMatcher.PayloadHash(payloadJson);

        switch (kind)
        {
            case TelefonchyEventKind.Cdr:
            {
                var body = CdrBody(root);
                var cuid = FirstOf(body, "cuid", "unique_id");
                var callId = Real(IdOf(body, "call_id"));
                return new Identity(callId is not null ? $"cdr:{callId}" : $"cdr:{cuid ?? hash}", null,
                    cuid ?? callId, Real(Text(body, "call_source")), Real(Text(body, "call_dest")), null);
            }
            case TelefonchyEventKind.CallEvent:
            {
                var cuid = FirstOf(root, "cuid", "unique_id");
                var eventName = Real(Text(root, "event"));
                return new Identity($"event:{cuid ?? "anon"}:{eventName ?? "unknown"}:{hash}", eventName, cuid,
                    Real(Text(root, "src")), Real(Text(root, "dest")), null);
            }
            case TelefonchyEventKind.IvrInput:
            {
                var unique = Real(Text(root, "unique_id"));
                return new Identity($"ivr:{unique ?? "anon"}:{hash}", null, unique, Real(Text(root, "src")),
                    Real(Text(root, "dst")), Child(root, "data") is { } digits ? Real(AsString(digits)) : null);
            }
            default:
                return new Identity($"unknown:{hash}", null, null, null, null, null);
        }
    }

    private static JsonElement CdrBody(JsonElement root)
        => Child(root, "data") is { ValueKind: JsonValueKind.Object } wrapped ? wrapped : root;

    // ---------------------------------------------------------------- CDR

    private async Task<string?> ApplyCdrAsync(JsonElement root, TelefonchyEvent entry,
        TelefonchySettings settings, DateTime now, CancellationToken ct)
    {
        var body = CdrBody(root);

        var cuid = FirstOf(body, "cuid", "unique_id");
        var rowId = Real(IdOf(body, "call_id"));
        if (cuid is null && rowId is null)
            throw new DomainRuleException("ضبط تماس بدون شناسه ارسال شده و قابل ثبت نیست.");

        var zone = TelefonchyWriter.ZoneOf(settings);
        var exten = IdOf(body, "exten", "id", "number", "exten_id");
        var caller = Real(Text(body, "call_source"));
        var callee = Real(Text(body, "call_dest"));
        var direction = Real(Text(body, "type"));
        var inbound = string.Equals(direction, "incoming", StringComparison.OrdinalIgnoreCase);
        var customerNumber = inbound ? caller : callee;

        var match = await writer.MatchAsync(customerNumber, exten, settings, ct);
        var owner = await writer.ResolveOwnerAsync(exten, match, settings, ct)
                    ?? throw new DomainRuleException(
                        "مالک این تماس مشخص نیست. در تنظیمات تلفنچی، مالک پیش‌فرض را انتخاب کنید.");

        var row = await writer.FindAsync(cuid, rowId, ct);
        var isNew = row is null;

        row ??= new TelefonchyCall
        {
            Cuid = Clip(cuid ?? $"row:{rowId}", Cuid)!,
            Origin = TelefonchyCallOrigin.Webhook,
            ReceivedAtUtc = now,
            OwnerId = owner
        };

        var ringAt = TelefonchyTime.JalaliToUtc(Text(body, "created_at"), zone) ??
                     TelefonchyTime.GregorianToUtc(Text(body, "created_at"), zone);
        var endedAt = TelefonchyTime.JalaliToUtc(Text(body, "ended_at"), zone) ??
                      TelefonchyTime.GregorianToUtc(Text(body, "ended_at"), zone);
        var wait = Number(body, "time_wait") ?? 0;
        var talk = Number(body, "time_talk") ?? 0;

        row.RowId ??= Clip(rowId, RowId);
        row.ObjectId ??= Clip(Real(IdOf(body, "object_id")), ObjectId);
        row.ServiceId ??= Clip(Real(IdOf(body, "service_id")) ?? settings.ServiceId, ServiceId);
        row.ServerNode ??= Clip(Real(Text(body, "server_id")), ServerNode);
        row.DirectionRaw = Clip(direction ?? row.DirectionRaw, Direction);
        row.StatusRaw = Clip(Real(Text(body, "status")) ?? row.StatusRaw, Status);
        row.SourceNumber = Clip(caller ?? row.SourceNumber, PhoneNumber);
        row.DestNumber = Clip(callee ?? row.DestNumber, PhoneNumber);
        row.TrunkNumber = Clip(Real(IdOf(body, "trunk", "number", "id")) ?? row.TrunkNumber, PhoneNumber);
        row.TrunkId ??= Clip(Real(Text(body, "trunk_id")), Ids);
        row.ExtenNumber = Clip(exten ?? row.ExtenNumber, Exten);
        row.ExtenName = Clip(Real(Text(body, "exten_name")) ?? row.ExtenName, Name);
        row.ProviderNote = Clip(Real(FirstOf(body, "note", "comment")) ?? row.ProviderNote, NoteText);
        row.WaitSeconds = wait > 0 ? wait : row.WaitSeconds;
        row.TalkSeconds = talk > 0 ? talk : row.TalkSeconds;
        row.FileId = Clip(FileIdOf(body, "file_id"), FileId) ?? row.FileId;
        row.RecordId = Clip(FileIdOf(body, "record_id"), FileId) ?? row.RecordId;
        row.SourceContactName = Clip(NameOf(body, "contact", "call_source"), Name) ?? row.SourceContactName;
        row.DestContactName = Clip(NameOf(body, "contact", "call_dest"), Name) ?? row.DestContactName;
        row.RingAtUtc ??= ringAt;
        row.StartedAtUtc ??= ringAt is { } start && wait > 0 ? start.AddSeconds(wait) : ringAt;
        row.EndedAtUtc = endedAt ?? row.EndedAtUtc ??
                         (talk > 0 && row.StartedAtUtc is { } talking ? talking.AddSeconds(talk) : null);

        // A CDR is the provider's own account of the call, so it outranks a row derived from a ring event.
        row.Origin = TelefonchyCallOrigin.Webhook;
        row.RawJson = body.GetRawText();
        row.UpdatedAtUtc = now;

        if (isNew) db.TelefonchyCalls.Add(row);
        entry.CallRowId = row.Id;

        TelefonchyWriter.ApplyMatch(row, match, now);
        entry.ContactId = row.ContactId ?? match.ContactId;
        entry.AccountId = row.AccountId ?? match.AccountId;

        var logged = settings.AutoLogCalls ? await writer.LogToCrmAsync(row, now, ct) : row.CallId;

        var who = row.DestContactName ?? row.SourceContactName ?? customerNumber ?? "بدون نام";
        return $"{(row.IsAnswered ? "تماس پاسخ‌داده‌شده" : "تماس بی‌پاسخ")} — {who}" +
               (logged is null ? "" : " | در CRM ثبت شد");
    }

    // ---------------------------------------------------------------- call events

    private async Task<string?> ApplyEventAsync(JsonElement root, TelefonchyEvent entry,
        TelefonchySettings settings, DateTime now, CancellationToken ct)
    {
        var cuid = FirstOf(root, "cuid", "unique_id");
        if (cuid is null)
            throw new DomainRuleException("رویداد تماس شناسه (cuid) ندارد.");

        var zone = TelefonchyWriter.ZoneOf(settings);
        var eventName = Real(Text(root, "event"));
        var ringing = string.Equals(eventName, "ringing", StringComparison.OrdinalIgnoreCase);
        var inbound = string.Equals(Text(root, "type"), "incoming", StringComparison.OrdinalIgnoreCase);
        var caller = Real(Text(root, "src"));
        var callee = Real(Text(root, "dest"));
        var exten = Real(IdOf(root, "exten", "number", "id"));
        var wall = TelefonchyTime.GregorianToUtc(Text(root, "datetime"), zone) ??
                   TelefonchyTime.JalaliToUtc(Text(root, "datetime"), zone) ??
                   TelefonchyTime.UnixToUtc(Number(root, "timestamp"));

        var match = await writer.MatchAsync(inbound ? caller : callee, exten, settings, ct);

        var row = await writer.FindAsync(cuid, null, ct);
        var isNew = row is null;

        row ??= new TelefonchyCall
        {
            Cuid = Clip(cuid, Cuid)!,
            Origin = TelefonchyCallOrigin.Event,
            ReceivedAtUtc = now,
            // An event carries no result, so only the extension or a CRM link can say who owns the row.
            OwnerId = await writer.ResolveOwnerAsync(exten, match, settings, ct)
                      ?? throw new DomainRuleException(
                          "مالک این تماس مشخص نیست. در تنظیمات تلفنچی، مالک پیش‌فرض را انتخاب کنید.")
        };

        row.ServiceId ??= Clip(Real(IdOf(root, "service_id")) ?? settings.ServiceId, ServiceId);
        row.DirectionRaw = Clip(Real(Text(root, "type")) ?? row.DirectionRaw, Direction);
        row.SourceNumber = Clip(caller ?? row.SourceNumber, PhoneNumber);
        row.DestNumber = Clip(callee ?? row.DestNumber, PhoneNumber);
        row.TrunkNumber = Clip(FirstOf(root, "trunk_number", "trunk_outgoing", "trunk_incoming") ??
                               row.TrunkNumber, PhoneNumber);
        row.ExtenNumber = Clip(exten ?? row.ExtenNumber, Exten);
        row.RawJson = root.GetRawText();
        row.UpdatedAtUtc = now;

        if (ringing) row.RingAtUtc ??= wall ?? now;
        // A hangup without a CDR tells us the channel closed, not whether anyone answered.
        else row.EndedAtUtc ??= wall ?? now;

        if (isNew) db.TelefonchyCalls.Add(row);
        entry.CallRowId = row.Id;

        TelefonchyWriter.ApplyMatch(row, match, now);
        entry.ContactId = row.ContactId;
        entry.AccountId = row.AccountId;

        return $"{(ringing ? "زنگ خوردن" : "پایان تماس")} — " +
               $"{row.SourceContactName ?? row.DestContactName ?? (inbound ? caller : callee) ?? "شماره ناشناس"}";
    }

    // ---------------------------------------------------------------- IVR input

    private async Task<string?> ApplyIvrAsync(JsonElement root, TelefonchyEvent entry, CancellationToken ct)
    {
        var digits = Child(root, "data") is { } data ? Real(AsString(data)) : null;
        if (string.IsNullOrEmpty(digits))
            throw new DomainRuleException("ورودی تلفن گویا خالی است.");

        // Kept as the string it arrived in: menu codes like 03 are not the number three.
        entry.IvrDigits = Clip(digits, 64);

        var cuid = Real(Text(root, "unique_id"));
        if (cuid is null) return $"ورودی منو: {digits}";

        var row = await writer.FindAsync(cuid, null, ct);
        if (row is null) return $"ورودی منو: {digits}";

        entry.CallRowId = row.Id;
        entry.ContactId = row.ContactId;
        entry.AccountId = row.AccountId;

        return $"ورودی منو: {digits}";
    }

    private async Task<TelefonchyIngestResultDto?> AlreadySeenAsync(string dedupeKey, CancellationToken ct)
    {
        var seen = await db.TelefonchyEvents.AsNoTracking()
            .Where(e => e.DedupeKey == dedupeKey)
            .Select(e => new { e.Id, e.Kind, e.State, e.Cuid, e.CallRowId, e.ContactId, e.AccountId })
            .FirstOrDefaultAsync(ct);

        return seen is null
            ? null
            : new TelefonchyIngestResultDto(seen.Id, true, seen.Kind, seen.State, seen.Cuid, seen.CallRowId,
                seen.ContactId, seen.AccountId, "این رویداد قبلاً ثبت شده بود.");
    }
}
