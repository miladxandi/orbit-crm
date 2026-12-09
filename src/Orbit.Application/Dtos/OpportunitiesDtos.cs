using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record OpportunityListItemDto(
    Guid Id,
    string Title,
    Guid? AccountId,
    string? AccountName,
    Guid? LeadId,
    string? LeadName,
    Guid StageId,
    string StageName,
    string? StageColor,
    OpportunityStatus Status,
    decimal Amount,
    string CurrencyCode,
    decimal AmountInDefault,
    decimal WeightedAmountInDefault,
    int Probability,
    DateTime? ExpectedCloseDateUtc,
    Priority Priority,
    Guid OwnerId,
    string OwnerName,
    string? NextAction,
    DateTime? NextActionDateUtc,
    DateTime CreatedAtUtc);

public record CommitteeMemberDto(
    Guid Id,
    Guid ContactId,
    string ContactName,
    string? Email,
    string? Phone,
    Guid? RelationshipId,
    string? JobTitle,
    string? DealRole,
    RelationshipType? RelationshipType,
    bool IsDecisionMaker,
    bool IsBlocker);

public record OpportunityDto(
    Guid Id,
    string Title,
    Guid? AccountId,
    string? AccountName,
    AccountType? AccountType,
    Guid? LeadId,
    string? LeadName,
    Guid? LeadSourceId,
    string? LeadSourceName,
    Guid StageId,
    string StageName,
    string? StageColor,
    OpportunityStatus Status,
    decimal Amount,
    string CurrencyCode,
    string? CurrencySymbol,
    decimal AmountInDefault,
    decimal WeightedAmount,
    decimal WeightedAmountInDefault,
    int Probability,
    DateTime? ExpectedCloseDateUtc,
    Priority Priority,
    Guid OwnerId,
    string OwnerName,
    string? Description,
    string? NextAction,
    DateTime? NextActionDateUtc,
    string? Competitors,
    string? LostReason,
    DateTime? ClosedAtUtc,
    IReadOnlyList<CommitteeMemberDto> Committee,
    IReadOnlyList<string> ContactNames,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    string? CreatedByName);

public record StageSummaryDto(Guid StageId, string StageName, string? Color, int Count, decimal Value,
    decimal ValueInDefault, decimal WeightedInDefault, int Probability, bool IsOpen, bool IsWon, bool IsLost,
    int SortOrder);

public class OpportunityFilters : ListQuery
{
    public Guid? StageId { get; set; }
    public OpportunityStatus? Status { get; set; }
    public Priority? Priority { get; set; }
    public Guid? AccountId { get; set; }
    public Guid? LeadSourceId { get; set; }
    public DateTime? CloseFromUtc { get; set; }
    public DateTime? CloseToUtc { get; set; }
    public bool IncludeCounts { get; set; }
}

public record OpportunityTabCounts(int All, int Open, int Won, int Lost, decimal OpenPipeline,
    decimal WeightedForecast, int ClosingThisMonth);

public class CreateOpportunityRequest
{
    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    public Guid? AccountId { get; set; }

    public Guid? LeadId { get; set; }

    [Required]
    public Guid StageId { get; set; }

    public Guid? OwnerId { get; set; }

    public Guid? LeadSourceId { get; set; }

    [Range(0, double.MaxValue)]
    public decimal Amount { get; set; }

    [Required, StringLength(3)]
    public string CurrencyCode { get; set; } = "IRR";

    [Range(0, 100)]
    public int? Probability { get; set; }

    public DateTime? ExpectedCloseDateUtc { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    [StringLength(4000)]
    public string? Description { get; set; }

    [StringLength(500)]
    public string? NextAction { get; set; }

    public DateTime? NextActionDateUtc { get; set; }

    [StringLength(1000)]
    public string? Competitors { get; set; }

    public IReadOnlyList<Guid> ContactIds { get; set; } = [];

    /// <summary>Optional per-contact role note keyed by contact id.</summary>
    public IReadOnlyDictionary<Guid, string>? ContactRoles { get; set; }
}

public class UpdateOpportunityRequest : CreateOpportunityRequest;

public class MoveStageRequest
{
    [Required]
    public Guid StageId { get; set; }

    /// <summary>Keeps the deal's own probability instead of adopting the stage default.</summary>
    public bool KeepProbability { get; set; }

    [StringLength(500)]
    public string? LostReason { get; set; }

    public DateTime? ClosedAtUtc { get; set; }
}

public class UpdateNextStepRequest
{
    [Required, StringLength(500)]
    public string NextAction { get; set; } = string.Empty;

    public DateTime? NextActionDateUtc { get; set; }
}

public class UpdateCommitteeRequest
{
    public IReadOnlyList<CommitteeMemberInput> Members { get; set; } = [];
}

public class CommitteeMemberInput
{
    [Required]
    public Guid ContactId { get; set; }

    public Guid? RelationshipId { get; set; }

    [StringLength(120)]
    public string? DealRole { get; set; }

    public bool IsDecisionMaker { get; set; }

    public bool IsBlocker { get; set; }
}

/// <summary>Kanban column payload: the stage plus the deals currently in it.</summary>
public record PipelineColumnDto(StageSummaryDto Stage, IReadOnlyList<OpportunityListItemDto> Deals);

public record PipelineBoardDto(IReadOnlyList<PipelineColumnDto> Columns, int OpenDealCount,
    decimal TotalPipeline, decimal WeightedForecast, string DefaultCurrency);
