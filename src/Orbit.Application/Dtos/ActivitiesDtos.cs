using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record ActivityDto(
    Guid Id,
    ActivityType Type,
    string Title,
    string? Body,
    DateTime OccurredAtUtc,
    Guid? PerformedById,
    string? PerformedByName,
    Guid? LeadId,
    string? LeadName,
    Guid? AccountId,
    string? AccountName,
    Guid? ContactId,
    string? ContactName,
    Guid? OpportunityId,
    string? OpportunityTitle,
    Guid? CallId,
    Guid? TaskId,
    Guid? NoteId,
    string? MetadataJson);

public class ActivityFilters : ListQuery
{
    public ActivityType? Type { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? AccountId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? OpportunityId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public bool IncludeCounts { get; set; }
}

public record ActivityCounts(int CallsCompleted, int EmailsSent, int NotesAdded, int DealsAdvanced);

public record ActivityFeedDto(IReadOnlyList<ActivityDto> Items, PagedResult<ActivityDto> Page,
    ActivityCounts? Counts);

public class CreateNoteRequest
{
    [Required, StringLength(8000)]
    public string Body { get; set; } = string.Empty;

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }

    public bool Pin { get; set; }
}

public record NoteDto(Guid Id, string Body, Guid AuthorId, string AuthorName, bool IsPinned,
    Guid? LeadId, Guid? AccountId, Guid? ContactId, Guid? OpportunityId, DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public class CreateActivityRequest
{
    [Required]
    public ActivityType Type { get; set; } = ActivityType.Note;

    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(4000)]
    public string? Body { get; set; }

    public DateTime? OccurredAtUtc { get; set; }

    public Guid? LeadId { get; set; }

    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? OpportunityId { get; set; }
}

public record AttachmentDto(Guid Id, string FileName, string ContentType, long SizeBytes,
    Guid? LeadId, Guid? AccountId, Guid? ContactId, Guid? OpportunityId, DateTime CreatedAtUtc,
    string? CreatedByName, string DownloadUrl);
