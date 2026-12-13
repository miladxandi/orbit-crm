using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// A scheduled or logged call. One row covers both halves of the design: the
/// plan (ScheduledAtUtc, Status=Planned) and the result (CompletedAtUtc,
/// Outcome, DurationMinutes) plus the follow-up it produced.
/// </summary>
public class Call : EntityBase, IDisplayable, IOwned
{
    [Required, StringLength(200)]
    public string Purpose { get; set; } = string.Empty;

    /// <summary>When the call is meant to happen. UTC.</summary>
    public DateTime ScheduledAtUtc { get; set; }

    public CallDirection Direction { get; set; } = CallDirection.Outbound;

    public CallStatus Status { get; set; } = CallStatus.Planned;

    public CallOutcome? Outcome { get; set; }

    public int? DurationMinutes { get; set; }

    [StringLength(4000)]
    public string? Notes { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    /// <summary>Next agreed conversation. Only set once the call has a result.</summary>
    public DateTime? FollowUpAtUtc { get; set; }

    [StringLength(1000)]
    public string? FollowUpNote { get; set; }

    public int ReminderMinutesBefore { get; set; } = 15;

    public bool ReminderSent { get; set; }

    /// <summary>Any combination of links; at least one of Lead/Account/Contact is required.</summary>
    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    /// <summary>Set when this call was created as the follow-up of another call.</summary>
    public Guid? FollowUpOfCallId { get; set; }

    public Call? FollowUpOfCall { get; set; }

    public ICollection<Call> FollowUps { get; set; } = [];

    public bool IsPlanned => Status == CallStatus.Planned;

    public bool IsOverdue(DateTime utcNow) => Status == CallStatus.Planned && ScheduledAtUtc < utcNow;

    /// <summary>
    /// Records the result. A completed call is always eligible for a follow-up,
    /// so the caller may pass one; passing null keeps the door open rather than
    /// closing the loop.
    /// </summary>
    public void Complete(CallOutcome outcome, int durationMinutes, string? notes, DateTime utcNow,
                         DateTime? followUpAtUtc = null, string? followUpNote = null)
    {
        if (durationMinutes < 0) throw new ArgumentOutOfRangeException(nameof(durationMinutes));
        if (Status == CallStatus.Cancelled)
            throw new BusinessRuleException("تماس لغو شده قابل تکمیل نیست.");

        Outcome = outcome;
        DurationMinutes = durationMinutes;
        Status = CallStatus.Completed;
        CompletedAtUtc = utcNow;
        if (!string.IsNullOrWhiteSpace(notes)) Notes = notes.Trim();

        if (followUpAtUtc.HasValue && followUpAtUtc.Value <= utcNow)
            throw new BusinessRuleException("زمان پیگیری باید بعد از زمان تماس باشد.");
        FollowUpAtUtc = followUpAtUtc;
        FollowUpNote = string.IsNullOrWhiteSpace(followUpNote) ? null : followUpNote.Trim();
    }

    public void Cancel(string? reason = null, DateTime? utcNow = null)
    {
        Status = CallStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(reason)) FollowUpNote = reason.Trim();
    }

    public void MarkMissed(DateTime utcNow)
    {
        Status = CallStatus.Missed;
        CompletedAtUtc = utcNow;
    }

    public string DisplayName => Purpose;
}

/// <summary>Work item with an owner and a due date, linkable to any CRM record.</summary>
public class TaskItem : EntityBase, IDisplayable, IOwned
{
    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(4000)]
    public string? Description { get; set; }

    public DateTime DueAtUtc { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    public TaskItemStatus Status { get; set; } = TaskItemStatus.Open;

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    public Guid? CallId { get; set; }

    public Call? Call { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public int ReminderMinutesBefore { get; set; } = 15;

    public bool IsOpen => Status is TaskItemStatus.Open or TaskItemStatus.InProgress;

    public bool IsOverdue(DateTime utcNow) => IsOpen && DueAtUtc < utcNow;

    public void Complete(DateTime utcNow)
    {
        Status = TaskItemStatus.Completed;
        CompletedAtUtc = utcNow;
    }

    public string DisplayName => Title;
}

/// <summary>Free-text note attached to any record. Also mirrored into the timeline.</summary>
public class Note : EntityBase
{
    [Required, StringLength(8000)]
    public string Body { get; set; } = string.Empty;

    public Guid AuthorId { get; set; }

    public User? Author { get; set; }

    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public Guid? OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    public bool IsPinned { get; set; }
}
