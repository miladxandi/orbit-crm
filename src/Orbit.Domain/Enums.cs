namespace Orbit.Domain;

/// <summary>System roles. Values are persisted, so never renumber them.</summary>
public enum UserRole
{
    SalesRepresentative = 1,
    SalesManager = 2,
    Administrator = 3
}

/// <summary>Whether a customer record is a legal entity or a natural person.</summary>
public enum AccountType
{
    Corporate = 1,
    Individual = 2
}

public enum AccountStatus
{
    Prospect = 1,
    Active = 2,
    Inactive = 3,
    Churned = 4
}

/// <summary>Lifecycle of a lead, independent from the deal pipeline.</summary>
public enum LeadStatus
{
    New = 1,
    Contacted = 2,
    Qualified = 3,
    Unqualified = 4,
    Converted = 5
}

public enum LeadQualification
{
    Unknown = 0,
    Cold = 1,
    Warm = 2,
    Hot = 3
}

/// <summary>Role a person plays inside one company. Kept per relationship, never on the person.</summary>
public enum RelationshipType
{
    PrimaryContact = 1,
    DecisionMaker = 2,
    TechnicalEvaluator = 3,
    Procurement = 4,
    Influencer = 5,
    Champion = 6,
    User = 7,
    Other = 99
}

public enum RelationshipStatus
{
    Active = 1,
    Inactive = 2,
    Ended = 3
}

public enum OpportunityStatus
{
    Open = 1,
    Won = 2,
    Lost = 3
}

public enum Priority
{
    Low = 1,
    Medium = 2,
    High = 3
}

public enum CallDirection
{
    Outbound = 1,
    Inbound = 2
}

public enum CallStatus
{
    Planned = 1,
    Completed = 2,
    Cancelled = 3,
    Missed = 4
}

/// <summary>Result of a call attempt. Drives whether a follow-up is required.</summary>
public enum CallOutcome
{
    Connected = 1,
    NoAnswer = 2,
    Voicemail = 3,
    Rescheduled = 4,
    WrongPerson = 5,
    CallbackRequested = 6
}

public enum TaskItemStatus
{
    Open = 1,
    InProgress = 2,
    Completed = 3,
    Cancelled = 4
}

/// <summary>Timeline entry kinds. Every entry is linked to the records it touches.</summary>
public enum ActivityType
{
    Call = 1,
    Meeting = 2,
    Note = 3,
    Email = 4,
    StatusChange = 5,
    DealUpdate = 6,
    Task = 7,
    FollowUp = 8,
    Conversion = 9,
    RelationshipChange = 10,
    File = 11,
    Created = 12,

    /// <summary>An SMS sent through the sms.ir line. Email already exists as 4.</summary>
    Sms = 13
}

public enum ReminderChannel
{
    InApp = 1,
    Email = 2,
    Sms = 3
}

/// <summary>Which Telefonchy webhook delivered a row.</summary>
public enum TelefonchyEventKind
{
    Unknown = 0,
    CallEvent = 1,
    Cdr = 2,
    IvrInput = 3
}

/// <summary>Lifecycle of a received webhook inside Orbit.</summary>
public enum TelefonchyEventState
{
    Received = 1,
    Processed = 2,
    Duplicate = 3,
    Ignored = 4,
    Failed = 5
}

/// <summary>How a call detail row entered Orbit.</summary>
public enum TelefonchyCallOrigin
{
    /// <summary>Pushed by the CDR webhook.</summary>
    Webhook = 1,

    /// <summary>Pulled from the calls list API during a sync.</summary>
    Api = 2,

    /// <summary>Derived from a ringing/hangup event with no CDR yet.</summary>
    Event = 3
}

/// <summary>How well a call detail row is tied to CRM records.</summary>
public enum TelefonchyMatchState
{
    Unmatched = 1,
    MatchedByExtension = 2,
    MatchedByPhone = 3,
    MatchedByText = 4,
    Manual = 5,
    Ignored = 6
}

/// <summary>State of the provider side AI analysis for one call.</summary>
public enum TelefonchyAnalysisState
{
    None = 1,
    Requested = 2,
    Running = 3,
    Completed = 4,
    Failed = 5
}

/// <summary>Whether Orbit stores the audio of an imported call.</summary>
public enum TelefonchyRecordingState
{
    /// <summary>Nothing fetched yet.</summary>
    None = 1,

    /// <summary>No audio exists for this call on the provider side.</summary>
    NotAvailable = 2,

    /// <summary>Audio is on disk.</summary>
    Stored = 3,

    /// <summary>A fetch was attempted and failed.</summary>
    Failed = 4
}

/// <summary>Which provider an outbound message goes out through.</summary>
public enum MessageChannel
{
    Sms = 1,
    Email = 2
}

/// <summary>
/// Where one message stands, across both providers. The two services report status in opposite
/// directions: sms.ir has no push webhook at all, so an SMS can only advance when the status worker
/// polls it; Resend has no status API at all, so an email can only advance when the signed webhook
/// arrives. Both vocabularies fold into this one so a card renders a single badge.
/// </summary>
public enum MessageState
{
    /// <summary>Persisted locally; the dispatch worker has not handed it to the provider yet.</summary>
    Queued = 1,

    /// <summary>The provider accepted a future send time and will release it without help.</summary>
    Scheduled = 2,

    /// <summary>The provider accepted the payload and is on its way. Awaits delivery confirmation.</summary>
    Submitted = 3,

    /// <summary>The provider reports it is still working: carrier processing or a delayed mailbox.</summary>
    Pending = 4,

    /// <summary>Confirmed at the handset or in the mailbox.</summary>
    Delivered = 5,

    /// <summary>Email only, and only after Delivered: the recipient opened it.</summary>
    Opened = 6,

    /// <summary>Accepted by the provider but it will never arrive: bounce, blacklist, carrier error.</summary>
    Undeliverable = 7,

    /// <summary>Never handed over: the provider refused it or the request itself failed.</summary>
    Failed = 8,

    /// <summary>Withdrawn from a provider-side queue before it went out.</summary>
    Cancelled = 9
}

/// <summary>What moved a message into a new state.</summary>
public enum MessageEventSource
{
    /// <summary>One of Orbit's own dispatch attempts: submitted, refused, retried.</summary>
    Dispatch = 1,

    /// <summary>A deliveryState polled from sms.ir, which never pushes one.</summary>
    SmsStatus = 2,

    /// <summary>A signed webhook pushed by Resend.</summary>
    EmailWebhook = 3,

    /// <summary>An operator acted on the row directly.</summary>
    Manual = 4
}

/// <summary>
/// The sms.ir deliveryState codes, verbatim. This is the only delivery feedback the service gives:
/// there is no inbound status webhook, so a value here arrives exclusively through polling.
/// </summary>
public enum SmsIrDeliveryState
{
    /// <summary>رسیده به گوشی</summary>
    DeliveredToHandset = 1,

    /// <summary>نرسیده به گوشی</summary>
    NotDeliveredToHandset = 2,

    /// <summary>پردازش در مخابرات</summary>
    ProcessingAtCarrier = 3,

    /// <summary>نرسیده به مخابرات</summary>
    NotReachedCarrier = 4,

    /// <summary>رسیده به مخابرات</summary>
    ReachedCarrier = 5,

    /// <summary>خطا</summary>
    Error = 6,

    /// <summary>لیست سیاه</summary>
    Blacklisted = 7
}

public static class MessageStates
{
    /// <summary>Persian label used on the card and in the timeline.</summary>
    public static string Label(MessageState state) => state switch
    {
        MessageState.Queued => "در صف ارسال",
        MessageState.Scheduled => "زمان‌بندی‌شده",
        MessageState.Submitted => "ارسال شد",
        MessageState.Pending => "در حال پردازش",
        MessageState.Delivered => "تحویل شد",
        MessageState.Opened => "باز شد",
        MessageState.Undeliverable => "تحویل نشد",
        MessageState.Failed => "ارسال نشد",
        MessageState.Cancelled => "لغو شد",
        _ => state.ToString()
    };

    /// <summary>No provider report can move a row out of these, so polling may stop looking at it.</summary>
    public static bool IsFinal(MessageState state) => state switch
    {
        MessageState.Delivered or MessageState.Opened or MessageState.Undeliverable
            or MessageState.Failed or MessageState.Cancelled => true,
        _ => false
    };

    /// <summary>
    /// A row still owes the provider a request: either Orbit has not submitted it, or it went out and the
    /// delivery outcome has not landed yet. Nothing in this set is safe to forget about.
    /// </summary>
    public static bool IsOpen(MessageState state) => !IsFinal(state);

    /// <summary>
    /// sms.ir hands back a deliveryState code and nothing else. The mapping is deliberately conservative:
    /// «رسیده به مخابرات» means the carrier has it, not that the handset does, so it is not Delivered.
    /// </summary>
    public static MessageState FromSmsDelivery(int? deliveryState) => deliveryState switch
    {
        (int)SmsIrDeliveryState.DeliveredToHandset => MessageState.Delivered,
        (int)SmsIrDeliveryState.ProcessingAtCarrier => MessageState.Pending,
        (int)SmsIrDeliveryState.ReachedCarrier => MessageState.Pending,
        (int)SmsIrDeliveryState.NotDeliveredToHandset => MessageState.Undeliverable,
        (int)SmsIrDeliveryState.NotReachedCarrier => MessageState.Undeliverable,
        (int)SmsIrDeliveryState.Error => MessageState.Undeliverable,
        (int)SmsIrDeliveryState.Blacklisted => MessageState.Undeliverable,
        _ => MessageState.Submitted
    };

    public static string Label(SmsIrDeliveryState? deliveryState) => deliveryState switch
    {
        SmsIrDeliveryState.DeliveredToHandset => "رسیده به گوشی",
        SmsIrDeliveryState.NotDeliveredToHandset => "نرسیده به گوشی",
        SmsIrDeliveryState.ProcessingAtCarrier => "پردازش در مخابرات",
        SmsIrDeliveryState.NotReachedCarrier => "نرسیده به مخابرات",
        SmsIrDeliveryState.ReachedCarrier => "رسیده به مخابرات",
        SmsIrDeliveryState.Error => "خطا در ارسال",
        SmsIrDeliveryState.Blacklisted => "لیست سیاه",
        _ => "نامشخص"
    };
}
