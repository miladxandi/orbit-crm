using System.ComponentModel.DataAnnotations;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Application.Dtos;

/// <summary>
/// Everything the Telefonchy screen needs. The connection token is write-only: it travels into the API on
/// save and never comes back, so the screen only learns whether one is set.
/// </summary>
public record TelefonchyStatusDto(
    bool Enabled,
    bool HasToken,
    string? TokenHint,
    string BaseUrl,
    string? ServiceId,
    IReadOnlyList<string> ServiceIds,
    /// <summary>Filled only when a token exists: the URL to paste into the Telefonchy panel.</summary>
    string? WebhookUrl,
    /// <summary>Which panel field each webhook URL belongs to.</summary>
    string? EventHookUrl,
    string? CdrHookUrl,
    string? IvrHookUrl,
    bool AutoLogCalls,
    bool AutoMatchByPhone,
    bool AutoAnalysis,
    bool FetchRecordings,
    string TimeZoneId,
    Guid? DefaultOwnerId,
    string? DefaultOwnerName,
    int SyncIntervalMinutes,
    DateTime? LastCallSyncAtUtc,
    DateTime? LastOperatorSyncAtUtc,
    DateTime? LastWebhookAtUtc,
    string? LastError,
    DateTime UpdatedAtUtc);

public class UpdateTelefonchySettingsRequest
{
    public bool Enabled { get; set; }

    [Required, StringLength(300)]
    public string BaseUrl { get; set; } = TelefonchySettings.DefaultBaseUrl;

    /// <summary>Null or blank keeps the stored token; a value replaces it.</summary>
    [StringLength(300)]
    public string? Token { get; set; }

    [StringLength(128)]
    public string? ServiceId { get; set; }

    [Required, StringLength(64)]
    public string TimeZoneId { get; set; } = "Asia/Tehran";

    public bool AutoLogCalls { get; set; } = true;

    public bool AutoMatchByPhone { get; set; } = true;

    /// <summary>Requests provider analysis automatically and writes the summary into the CRM call.</summary>
    public bool AutoAnalysis { get; set; } = true;

    public bool FetchRecordings { get; set; }

    public Guid? DefaultOwnerId { get; set; }

    public int SyncIntervalMinutes { get; set; } = 10;

    /// <summary>Invalidates every webhook URL already handed to the provider panel.</summary>
    public bool RotateWebhookSecret { get; set; }
}

public record TelefonchyCountersDto(
    int TotalCalls,
    int Unmatched,
    int Answered,
    int Missed,
    long TalkSeconds,
    int WithRecording,
    int AnalysisPending,
    int EventsToday);

public record TelefonchyLineDto(string ServiceId, string Number, string? TrunkId, long? CreditValue,
    string? CreditExpiresAt, DateTime? RefreshedAtUtc);

public record TelefonchyExtensionDto(string ServiceId, string Number, string? Name, Guid? UserId,
    string? UserName, DateTime? RefreshedAtUtc);

public record TelefonchyOperatorDto(string ServiceId, string Exten, string? Name, string State,
    string? StateLabel, bool IsOnline, DateTime? StateChangedAtUtc);

public record TelefonchyVoicemailDto(Guid Id, string FileId, string? Cuid, long SizeBytes, string ContentType,
    DateTime FetchedAtUtc, bool IsHeard, DateTime? HeardAtUtc, string? FetchedByName, string ContentUrl);

public record TelefonchySmartCallDto(Guid Id, string RequestId, string? Cuid, string ServiceId, string Exten,
    string Destination, string CallStatus, string? FailureReason, Guid CreatedById, string CreatedByName,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc, Guid? LeadId, Guid? AccountId, Guid? ContactId);

public record TelefonchyOverviewDto(
    TelefonchyStatusDto Status,
    TelefonchyCountersDto Counters,
    IReadOnlyList<TelefonchyLineDto> Lines,
    IReadOnlyList<TelefonchyExtensionDto> Extensions,
    IReadOnlyList<TelefonchyOperatorDto> Operators);

public record TelefonchyCallDto(
    Guid Id,
    string Cuid,
    string? DirectionRaw,
    string? StatusRaw,
    string? SourceNumber,
    string? DestNumber,
    string? ExtenNumber,
    string? ExtenName,
    string? TrunkNumber,
    int? WaitSeconds,
    int? TalkSeconds,
    DateTime? RingAtUtc,
    DateTime? StartedAtUtc,
    DateTime? EndedAtUtc,
    string? ProviderNote,
    bool HasRecording,
    TelefonchyRecordingState RecordingState,
    long? RecordingBytes,
    TelefonchyAnalysisState AnalysisState,
    string? AnalysisStatusRaw,
    int? AnalysisProgress,
    string? AnalysisSummary,
    TelefonchyCallOrigin Origin,
    TelefonchyMatchState MatchState,
    DateTime ReceivedAtUtc,
    Guid OwnerId,
    string OwnerName,
    Guid? LeadId,
    string? LeadName,
    Guid? AccountId,
    string? AccountName,
    Guid? ContactId,
    string? ContactName,
    Guid? OpportunityId,
    string? OpportunityTitle,
    Guid? CallId);

public record TelefonchyCallDetailDto(
    TelefonchyCallDto Call,
    string? RawJson,
    string? FileName,
    string? RecordId,
    string? FileId,
    string? Outcome,
    string? Sentiment,
    string? ContentUrl,
    IReadOnlyList<TelefonchyEventDto> Events);

public record TelefonchyEventDto(
    Guid Id,
    TelefonchyEventKind Kind,
    string? EventName,
    string? Cuid,
    string? SourceNumber,
    string? DestNumber,
    string? IvrDigits,
    TelefonchyEventState State,
    string? Error,
    DateTime ReceivedAtUtc,
    Guid? CallRowId,
    Guid? ContactId,
    string? ContactName,
    Guid? AccountId,
    string? AccountName);

public class TelefonchyCallFilters : ListQuery
{
    /// <summary>incoming / outgoing, matched against the provider's own wording.</summary>
    public string? Direction { get; set; }

    public string? Status { get; set; }

    public TelefonchyMatchState? MatchState { get; set; }

    public TelefonchyAnalysisState? AnalysisState { get; set; }

    public bool? HasRecording { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? LeadId { get; set; }

    public string? Exten { get; set; }

    public DateTime? FromUtc { get; set; }

    public DateTime? ToUtc { get; set; }
}

public class TelefonchyEventFilters : ListQuery
{
    public TelefonchyEventKind? Kind { get; set; }

    public TelefonchyEventState? State { get; set; }

    public DateTime? FromUtc { get; set; }

    public DateTime? ToUtc { get; set; }
}

/// <summary>Manual correction when automatic matching gets it wrong.</summary>
public class LinkTelefonchyCallRequest
{
    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    public Guid? OwnerId { get; set; }

    /// <summary>False marks the row as deliberately ignored, so sync stops offering it.</summary>
    public bool KeepMatching { get; set; } = true;
}

public class TelefonchyClickToCallRequest
{
    /// <summary>Defaults to the extension mapped to the signed-in user when omitted.</summary>
    [StringLength(32)]
    public string? Exten { get; set; }

    [Required, StringLength(32)]
    public string To { get; set; } = string.Empty;

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }
}

public record TelefonchyConnectionTestDto(bool Ok, string Message, int LatencyMs, int ServiceCount,
    int CallCount, string? ServerTimeUtc, string? Error);

public record TelefonchySyncResultDto(int Fetched, int Created, int Updated, int Matched, int Logged,
    int Recordings, int Pages, string? Error, int Backfilled = 0);

public record TelefonchyCityDto(string LocationId, string Name);

public record TelefonchyProvinceDto(string Province, IReadOnlyList<TelefonchyCityDto> Cities);

public record TelefonchyServerTimeDto(long Unix, string? Persian, string? Gregorian);

/// <summary>
/// What Orbit did with one delivered webhook. A ringing event answers with the record it resolved so the
/// caller can pop the right screen straight away.
/// </summary>
public record TelefonchyIngestResultDto(
    Guid EventId,
    bool Duplicate,
    TelefonchyEventKind Kind,
    TelefonchyEventState State,
    string? Cuid,
    Guid? CallRowId,
    Guid? ContactId,
    Guid? AccountId,
    string? Detail);
