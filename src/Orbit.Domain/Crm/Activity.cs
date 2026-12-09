using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// One entry in the chronological timeline. Every activity points at the records
/// it belongs to, so a person, a company, a lead and a deal each render their own
/// continuous story from the same rows.
/// </summary>
public class Activity : EntityBase
{
    public ActivityType Type { get; set; } = ActivityType.Note;

    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(4000)]
    public string? Body { get; set; }

    public DateTime OccurredAtUtc { get; set; }

    public Guid? PerformedById { get; set; }

    public User? PerformedBy { get; set; }

    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    /// <summary>Source record so the timeline entry can be opened.</summary>
    public Guid? CallId { get; set; }

    public Call? Call { get; set; }

    public Guid? TaskId { get; set; }

    public TaskItem? Task { get; set; }

    public Guid? NoteId { get; set; }

    public Note? Note { get; set; }

    /// <summary>Machine readable payload (old/new values for status changes, amounts, ...).</summary>
    public string? MetadataJson { get; set; }

    public static Activity Create(ActivityType type, string title, DateTime occurredAtUtc, Guid? performedById,
        string? body = null, Guid? leadId = null, Guid? accountId = null, Guid? contactId = null,
        Guid? opportunityId = null, Guid? callId = null, Guid? taskId = null, Guid? noteId = null,
        object? metadata = null)
    {
        return new Activity
        {
            Type = type,
            Title = title,
            Body = body,
            OccurredAtUtc = occurredAtUtc,
            PerformedById = performedById,
            LeadId = leadId,
            AccountId = accountId,
            ContactId = contactId,
            OpportunityId = opportunityId,
            CallId = callId,
            TaskId = taskId,
            NoteId = noteId,
            MetadataJson = metadata is null ? null : JsonSerializer.Serialize(metadata)
        };
    }
}

/// <summary>Due notification for a user, generated from calls, tasks and follow-ups.</summary>
public class Reminder : EntityBase
{
    [Required, StringLength(300)]
    public string Message { get; set; } = string.Empty;

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public DateTime DueAtUtc { get; set; }

    public ReminderChannel Channel { get; set; } = ReminderChannel.InApp;

    public bool IsSent { get; set; }

    public DateTime? SentAtUtc { get; set; }

    public bool IsRead { get; set; }

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    public Guid? CallId { get; set; }

    public Guid? TaskId { get; set; }
}

/// <summary>File stored on disk or blob storage, linked polymorphically to a record.</summary>
public class Attachment : EntityBase
{
    [Required, StringLength(255)]
    public string FileName { get; set; } = string.Empty;

    [Required, StringLength(200)]
    public string ContentType { get; set; } = "application/octet-stream";

    public long SizeBytes { get; set; }

    /// <summary>Server side path; never exposed to clients directly.</summary>
    [Required, StringLength(500)]
    public string StoragePath { get; set; } = string.Empty;

    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    public Guid? CallId { get; set; }

    public string? Sha256 { get; set; }
}

/// <summary>Who changed what, kept outside the mutable records themselves.</summary>
public class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? UserId { get; set; }

    public string UserName { get; set; } = string.Empty;

    [Required, StringLength(60)]
    public string Action { get; set; } = string.Empty;

    [Required, StringLength(60)]
    public string EntityType { get; set; } = string.Empty;

    public Guid EntityId { get; set; }

    public string? ChangesJson { get; set; }

    [StringLength(64)]
    public string? IpAddress { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
