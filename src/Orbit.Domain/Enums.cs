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
    Created = 12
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
