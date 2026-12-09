using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// Telefonchy cloud-telephony integration: the connection, the call detail records it pushes and pulls,
/// and the raw webhook traffic. Nothing here inherits <see cref="Common.EntityBase"/> — these are telecom
/// history, so they are never soft deleted and a user cannot edit them into a different story.
/// Wire field names are kept as the provider spells them in the raw payload columns.
/// </summary>
public class TelefonchySettings
{
    public int Id { get; set; } = 1;

    /// <summary>Master switch. Off stops polling and makes the webhook endpoints answer 404.</summary>
    public bool Enabled { get; set; }

    [Required, StringLength(300)]
    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>
    /// The webservice-token. Sent as a header on every call and compared against the token an event
    /// webhook carries. Never returned by the API.
    /// </summary>
    [StringLength(300)]
    public string? Token { get; set; }

    /// <summary>Phone-system service the rows belong to, from /services.</summary>
    [StringLength(128)]
    public string? ServiceId { get; set; }

    /// <summary>
    /// Secret segment of the webhook URL. Telefonchy offers no signing header, so the URL itself is
    /// the credential.
    /// </summary>
    [Required, StringLength(128)]
    public string WebhookSecret { get; set; } = string.Empty;

    /// <summary>Wall-clock zone of the provider's timestamps; they are naive and Iranian.</summary>
    [Required, StringLength(64)]
    public string TimeZoneId { get; set; } = "Asia/Tehran";

    /// <summary>Turn an imported call into a CRM call record once it is matched to a person.</summary>
    public bool AutoLogCalls { get; set; } = true;

    /// <summary>Match an unknown caller number against contacts, leads and customers.</summary>
    public bool AutoMatchByPhone { get; set; } = true;

    /// <summary>Ask the provider to analyse answered calls so the summary can land on the CRM record.</summary>
    public bool AutoAnalysis { get; set; } = true;

    /// <summary>Download call audio during sync. Costs one provider quota unit per file.</summary>
    public bool FetchRecordings { get; set; }

    /// <summary>Owner for rows that match no extension and no CRM record.</summary>
    public Guid? DefaultOwnerId { get; set; }

    public int SyncIntervalMinutes { get; set; } = 10;

    public DateTime? LastCallSyncAtUtc { get; set; }

    public DateTime? LastOperatorSyncAtUtc { get; set; }

    public DateTime? LastWebhookAtUtc { get; set; }

    [StringLength(1000)]
    public string? LastError { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public const string DefaultBaseUrl = "https://panel.telefonchy.com/webservice/v1";
}

/// <summary>
/// One call detail record as the provider reported it. <see cref="Cuid"/> is the identity the whole
/// Telefonchy contract revolves around: the event webhook, the CDR, the audio endpoints and the analysis
/// endpoints all key on it, so it is the natural unique key here.
/// </summary>
public class TelefonchyCall : IOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, StringLength(64)]
    public string Cuid { get; set; } = string.Empty;

    /// <summary>Database id the provider hands back for the same call (used by /call?call_id=).</summary>
    [StringLength(64)]
    public string? RowId { get; set; }

    [StringLength(64)]
    public string? ObjectId { get; set; }

    [StringLength(128)]
    public string? ServiceId { get; set; }

    [StringLength(32)]
    public string? ServerNode { get; set; }

    /// <summary>incoming | outgoing, exactly as the provider sends it.</summary>
    [StringLength(16)]
    public string? DirectionRaw { get; set; }

    /// <summary>ANSWERED | NO ANSWER | BUSY, ... not an enum: the provider never enumerates them.</summary>
    [StringLength(32)]
    public string? StatusRaw { get; set; }

    [StringLength(32)]
    public string? SourceNumber { get; set; }

    [StringLength(32)]
    public string? DestNumber { get; set; }

    [StringLength(32)]
    public string? TrunkNumber { get; set; }

    [StringLength(64)]
    public string? TrunkId { get; set; }

    [StringLength(32)]
    public string? ExtenNumber { get; set; }

    [StringLength(160)]
    public string? ExtenName { get; set; }

    public int? WaitSeconds { get; set; }

    public int? TalkSeconds { get; set; }

    public DateTime? RingAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? EndedAtUtc { get; set; }

    [StringLength(1000)]
    public string? ProviderNote { get; set; }

    /// <summary>Audio file id from the CDR (file_id) — needed with cuid to download the recording.</summary>
    [StringLength(64)]
    public string? FileId { get; set; }

    /// <summary>Audio filename from the calls list (file_record); empty means the call was not recorded.</summary>
    [StringLength(255)]
    public string? FileName { get; set; }

    /// <summary>CDR record id — needed to fetch the per-channel audio of an AI call.</summary>
    [StringLength(64)]
    public string? RecordId { get; set; }

    /// <summary>Names and ids the provider resolved for each side of the call.</summary>
    [StringLength(160)]
    public string? SourceContactName { get; set; }

    [StringLength(160)]
    public string? DestContactName { get; set; }

    public TelefonchyCallOrigin Origin { get; set; } = TelefonchyCallOrigin.Webhook;

    public DateTime ReceivedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Full last-seen payload, so a mapping change never needs a re-pull.</summary>
    public string? RawJson { get; set; }

    public TelefonchyMatchState MatchState { get; set; } = TelefonchyMatchState.Unmatched;

    public DateTime? MatchedAtUtc { get; set; }

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    /// <summary>CRM rows the call was matched to.</summary>
    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    /// <summary>CRM call record created from this row, when AutoLogCalls is on.</summary>
    public Guid? CallId { get; set; }

    public Call? Call { get; set; }

    public TelefonchyRecordingState RecordingState { get; set; } = TelefonchyRecordingState.None;

    /// <summary>Path relative to the attachment root; never handed to a client directly.</summary>
    [StringLength(500)]
    public string? RecordingPath { get; set; }

    [StringLength(64)]
    public string? RecordingContentType { get; set; }

    public long? RecordingBytes { get; set; }

    public DateTime? RecordingFetchedAtUtc { get; set; }

    public TelefonchyAnalysisState AnalysisState { get; set; } = TelefonchyAnalysisState.None;

    /// <summary>analysis_status from the provider: requesting | queued | transcribing | analyzing | ...</summary>
    [StringLength(32)]
    public string? AnalysisStatusRaw { get; set; }

    public int? AnalysisProgress { get; set; }

    [StringLength(2000)]
    public string? AnalysisSummary { get; set; }

    [StringLength(500)]
    public string? AnalysisOutcome { get; set; }

    [StringLength(1000)]
    public string? AnalysisSentiment { get; set; }

    public DateTime? AnalysisRequestedAtUtc { get; set; }

    public DateTime? AnalysisCompletedAtUtc { get; set; }

    /// <summary>Report text, transcript and keywords, kept as delivered rather than split into columns.</summary>
    public string? AnalysisJson { get; set; }

    /// <summary>
    /// The provider writes «ANSWERED» and «NO ANSWER», so the negative spellings are ruled out before the
    /// substring test; a bare Contains("answer") would report every missed call as one that was taken.
    /// </summary>
    public bool IsAnswered
    {
        get
        {
            if ((TalkSeconds ?? 0) > 0) return true;
            if (StatusRaw is not { } status) return false;

            var plain = status.Replace(" ", "").Replace("_", "").Replace("-", "").ToUpperInvariant();
            return !plain.Contains("NOANSWER") && !plain.Contains("UNANSWER") && plain.Contains("ANSWER");
        }
    }
}

/// <summary>
/// A webhook body exactly as it arrived. This table is the audit trail: when the provider changes its
/// payload, the evidence is already on disk. Repeated deliveries of the same event collapse on
/// <see cref="DedupeKey"/> because the provider documents no retry policy.
/// </summary>
public class TelefonchyEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public TelefonchyEventKind Kind { get; set; } = TelefonchyEventKind.Unknown;

    [Required, StringLength(200)]
    public string DedupeKey { get; set; } = string.Empty;

    /// <summary>ringing | hangup for call events; null for the other kinds.</summary>
    [StringLength(32)]
    public string? EventName { get; set; }

    [StringLength(64)]
    public string? Cuid { get; set; }

    [StringLength(32)]
    public string? SourceNumber { get; set; }

    [StringLength(32)]
    public string? DestNumber { get; set; }

    /// <summary>Digits pressed in the voice menu, kept as a string so leading zeros survive.</summary>
    [StringLength(64)]
    public string? IvrDigits { get; set; }

    [Required]
    public string PayloadJson { get; set; } = string.Empty;

    public DateTime ReceivedAtUtc { get; set; }

    public TelefonchyEventState State { get; set; } = TelefonchyEventState.Received;

    [StringLength(1000)]
    public string? Error { get; set; }

    [StringLength(64)]
    public string? RemoteIp { get; set; }

    public Guid? CallRowId { get; set; }

    public TelefonchyCall? CallRow { get; set; }

    /// <summary>Set when a ringing event found a contact, so the screen pop has something to point at.</summary>
    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }
}

/// <summary>
/// Snapshot of a service line from /services. Credit is reported by the older contract and may be absent,
/// so it stays nullable rather than defaulting to zero.
/// </summary>
public class TelefonchyLine
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, StringLength(128)]
    public string ServiceId { get; set; } = string.Empty;

    [Required, StringLength(64)]
    public string Number { get; set; } = string.Empty;

    [StringLength(64)]
    public string? TrunkId { get; set; }

    public long? CreditValue { get; set; }

    /// <summary>Charge expiry as the provider prints it (a Jalali date-time string).</summary>
    [StringLength(32)]
    public string? CreditExpiresAt { get; set; }

    public DateTime RefreshedAtUtc { get; set; }
}

/// <summary>An internal extension from /services, optionally bound to the Orbit user who works on it.</summary>
public class TelefonchyExtension
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, StringLength(128)]
    public string ServiceId { get; set; } = string.Empty;

    [Required, StringLength(32)]
    public string Number { get; set; } = string.Empty;

    [StringLength(160)]
    public string? Name { get; set; }

    /// <summary>Drives the owner of an imported call when the caller line matches no CRM record.</summary>
    public Guid? UserId { get; set; }

    public User? User { get; set; }

    public DateTime RefreshedAtUtc { get; set; }
}

/// <summary>Live operator state from /operators/status, replaced wholesale on every refresh.</summary>
public class TelefonchyOperator
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, StringLength(128)]
    public string ServiceId { get; set; } = string.Empty;

    [Required, StringLength(32)]
    public string Exten { get; set; } = string.Empty;

    [StringLength(160)]
    public string? Name { get; set; }

    /// <summary>Idle | InUse | Ringing | Hold | Pause | Unavailable | Unknown.</summary>
    [Required, StringLength(32)]
    public string State { get; set; } = "Unknown";

    [StringLength(64)]
    public string? StateLabel { get; set; }

    public bool IsOnline { get; set; }

    public DateTime? StateChangedAtUtc { get; set; }

    public DateTime RefreshedAtUtc { get; set; }
}

/// <summary>
/// A voicemail whose audio Orbit downloaded. The provider documents no voicemail list endpoint, so a row
/// appears when its file id is fetched rather than from a sync.
/// </summary>
public class TelefonchyVoicemail
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, StringLength(64)]
    public string FileId { get; set; } = string.Empty;

    [StringLength(64)]
    public string? Cuid { get; set; }

    [Required, StringLength(500)]
    public string StoragePath { get; set; } = string.Empty;

    [Required, StringLength(64)]
    public string ContentType { get; set; } = "audio/mpeg";

    public long SizeBytes { get; set; }

    public DateTime FetchedAtUtc { get; set; }

    public bool IsHeard { get; set; }

    public DateTime? HeardAtUtc { get; set; }

    /// <summary>Who pulled it into Orbit, so a teammate can ask them about it.</summary>
    public Guid? FetchedById { get; set; }

    public User? FetchedBy { get; set; }
}

/// <summary>
/// A click-to-call request and where it got to. The provider tracks it by request id, and the call only
/// becomes a normal CDR later, so this row is the bridge between the button and the call.
/// </summary>
public class TelefonchySmartCall
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, StringLength(128)]
    public string RequestId { get; set; } = string.Empty;

    [StringLength(128)]
    public string? OriginatedCallId { get; set; }

    [StringLength(64)]
    public string? Cuid { get; set; }

    [Required, StringLength(128)]
    public string ServiceId { get; set; } = string.Empty;

    [Required, StringLength(32)]
    public string Exten { get; set; } = string.Empty;

    [Required, StringLength(32)]
    public string Destination { get; set; } = string.Empty;

    /// <summary>requested | queued | routing | dialing | answered | failed.</summary>
    [Required, StringLength(32)]
    public string CallStatus { get; set; } = "requested";

    [StringLength(500)]
    public string? FailureReason { get; set; }

    public Guid CreatedById { get; set; }

    public User? CreatedBy { get; set; }

    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
