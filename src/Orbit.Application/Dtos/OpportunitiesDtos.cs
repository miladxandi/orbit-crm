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

/// <summary>
/// Turns a deal that has no customer yet into one. An existing account may be linked instead of
/// creating a new one; the person on the deal (its lead, or its buying committee) is linked along.
/// </summary>
public class ConvertOpportunityRequest
{
    /// <summary>Existing customer to link the deal to. Null creates a new one.</summary>
    public Guid? AccountId { get; set; }

    /// <summary>Name of the new customer; defaults to the lead's company, then the lead, then the deal title.</summary>
    [StringLength(200)]
    public string? AccountName { get; set; }

    /// <summary>Individual | Corporate. Null derives it from the lead.</summary>
    public AccountType? Type { get; set; }

    [EmailAddress, StringLength(160)]
    public string? Email { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [StringLength(120)]
    public string? City { get; set; }

    /// <summary>Existing person to link as the main contact. Null takes the lead's person, or the committee.</summary>
    public Guid? ContactId { get; set; }

    /// <summary>Role of that person inside the new customer.</summary>
    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;

    [StringLength(120)]
    public string? JobTitle { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }
}

public record ConvertOpportunityResult(
    Guid OpportunityId,
    Guid AccountId,
    string AccountName,
    bool AccountCreated,
    Guid? ContactId,
    string? ContactName,
    int RelationshipsLinked,
    int NotesMoved,
    int CallsMoved,
    int TasksMoved,
    int ActivitiesMoved);

/// <summary>Kanban column payload: the stage plus the deals currently in it.</summary>
public record PipelineColumnDto(StageSummaryDto Stage, IReadOnlyList<OpportunityListItemDto> Deals);

public record PipelineBoardDto(IReadOnlyList<PipelineColumnDto> Columns, int OpenDealCount,
    decimal TotalPipeline, decimal WeightedForecast, string DefaultCurrency);
