using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record CallListItemDto(
    Guid Id,
    string Purpose,
    DateTime ScheduledAtUtc,
    CallDirection Direction,
    CallStatus Status,
    CallOutcome? Outcome,
    int? DurationMinutes,
    string? Notes,
    DateTime? FollowUpAtUtc,
    int ReminderMinutesBefore,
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
    decimal? OpportunityAmount,
    string? OpportunityCurrency,
    bool IsOverdue,
    DateTime CreatedAtUtc,
    Guid? TelefonchyCallId = null,
    TelefonchyAnalysisState? AnalysisState = null,
    string? AnalysisSummary = null);

public record CallDto(
    Guid Id,
    string Purpose,
    DateTime ScheduledAtUtc,
    CallDirection Direction,
    CallStatus Status,
    CallOutcome? Outcome,
    int? DurationMinutes,
    string? Notes,
    DateTime? CompletedAtUtc,
    DateTime? FollowUpAtUtc,
    string? FollowUpNote,
    int ReminderMinutesBefore,
    bool ReminderSent,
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
    decimal? OpportunityAmount,
    string? OpportunityCurrency,
    string? OpportunityStageName,
    Guid? FollowUpOfCallId,
    Guid? FollowUpCallId,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    /// <summary>The Telefonchy report behind this call, when the call came from the cloud phone.</summary>
    Guid? TelefonchyCallId = null,
    TelefonchyAnalysisState? AnalysisState = null,
    string? AnalysisSummary = null,
    string? AnalysisOutcome = null,
    string? AnalysisSentiment = null);

/// <summary>
/// The heading the automatic phone summary writes inside a call's own notes. The UI strips everything from
/// it down because it renders the same text as a structured block, and both live in <see cref="CallDto"/>.
/// </summary>
public static class CallAnalysisText
{
    public const string Marker = "خلاصهٔ هوشمند تماس (تلفنچی)";

    /// <summary>The hand-written part of a note field, without the section the integration owns.</summary>
    public static string? WithoutAnalysis(string? notes)
    {
        if (string.IsNullOrEmpty(notes)) return notes;

        var cut = notes.IndexOf(Marker, StringComparison.Ordinal);
        return cut < 0 ? notes : notes[..cut].TrimEnd();
    }
}

public class CallFilters : ListQuery{
    public CallStatus? Status { get; set; }
    public CallDirection? Direction { get; set; }
    public CallOutcome? Outcome { get; set; }

    /// <summary>today / upcoming / overdue / completed buckets.</summary>
    public CallBucket? Bucket { get; set; }

    public Guid? AccountId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? OpportunityId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public bool IncludeCounts { get; set; }
}

public enum CallBucket
{
    Today,
    Upcoming,
    Overdue,
    Completed,
    All
}

public record CallBucketCounts(int DueToday, int Overdue, int CompletedThisWeek, int Upcoming);

public class ScheduleCallRequest
{
    [Required, StringLength(200)]
    public string Purpose { get; set; } = string.Empty;

    [Required]
    public DateTime ScheduledAtUtc { get; set; }

    public CallDirection Direction { get; set; } = CallDirection.Outbound;

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    public Guid? OwnerId { get; set; }

    [StringLength(4000)]
    public string? Notes { get; set; }

    public int ReminderMinutesBefore { get; set; } = 15;
}

public class UpdateCallRequest : ScheduleCallRequest;

public class CompleteCallRequest
{
    [Required]
    public CallOutcome Outcome { get; set; }

    [Range(0, 1440)]
    public int DurationMinutes { get; set; }

    [Required, StringLength(4000)]
    public string Notes { get; set; } = string.Empty;

    /// <summary>When omitted, the call is completed without a new follow-up.</summary>
    public DateTime? FollowUpAtUtc { get; set; }

    [StringLength(1000)]
    public string? FollowUpNote { get; set; }

    public int FollowUpReminderMinutesBefore { get; set; } = 15;

    /// <summary>Also create a task for the follow-up instead of another call.</summary>
    public bool FollowUpAsTask { get; set; }

    public DateTime? CompletedAtUtc { get; set; }
}

public class CancelCallRequest
{
    [StringLength(500)]
    public string? Reason { get; set; }
}

public record TaskDto(
    Guid Id,
    string Title,
    string? Description,
    DateTime DueAtUtc,
    Priority Priority,
    TaskItemStatus Status,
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
    Guid? CallId,
    DateTime? CompletedAtUtc,
    bool IsOverdue,
    DateTime CreatedAtUtc);

public class TaskFilters : ListQuery
{
    public TaskItemStatus? Status { get; set; }
    public Priority? Priority { get; set; }
    public bool OnlyOverdue { get; set; }
    public Guid? AccountId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? OpportunityId { get; set; }
    public DateTime? DueFromUtc { get; set; }
    public DateTime? DueToUtc { get; set; }
}

public class CreateTaskRequest
{
    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(4000)]
    public string? Description { get; set; }

    [Required]
    public DateTime DueAtUtc { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    public Guid? OwnerId { get; set; }

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    public Guid? CallId { get; set; }

    public int ReminderMinutesBefore { get; set; } = 15;
}

public class UpdateTaskRequest : CreateTaskRequest
{
    public TaskItemStatus Status { get; set; } = TaskItemStatus.Open;
}

/// <summary>Combined agenda used by the Calls & tasks screen.</summary>
public record ActivityAgendaDto(
    CallBucketCounts Counts,
    IReadOnlyList<CallListItemDto> ScheduledToday,
    IReadOnlyList<CallListItemDto> Overdue,
    IReadOnlyList<CallListItemDto> Upcoming,
    IReadOnlyList<CallListItemDto> RecentlyCompleted,
    IReadOnlyList<TaskDto> OpenTasks,
    IReadOnlyList<TaskDto> OverdueTasks);
