using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record LeadListItemDto(
    Guid Id,
    string FullName,
    string? CompanyName,
    AccountType Type,
    string? Email,
    string? Phone,
    string? JobTitle,
    LeadStatus Status,
    LeadQualification Qualification,
    Priority Priority,
    decimal EstimatedValue,
    string CurrencyCode,
    decimal EstimatedValueInDefault,
    Guid OwnerId,
    string OwnerName,
    Guid? LeadSourceId,
    string? LeadSourceName,
    DateTime? FollowUpAtUtc,
    bool IsConverted,
    Guid? ConvertedAccountId,
    Guid? ConvertedContactId,
    DateTime CreatedAtUtc);

public record LeadDto(
    Guid Id,
    string FullName,
    AccountType Type,
    string? CompanyName,
    string? JobTitle,
    string? Email,
    string? Phone,
    string? City,
    Guid? LeadSourceId,
    string? LeadSourceName,
    string? Channel,
    LeadStatus Status,
    LeadQualification Qualification,
    Priority Priority,
    decimal EstimatedValue,
    string CurrencyCode,
    decimal EstimatedValueInDefault,
    Guid OwnerId,
    string OwnerName,
    string? Notes,
    DateTime? FollowUpAtUtc,
    Guid? AccountId,
    string? AccountName,
    Guid? ContactId,
    string? ContactName,
    RelationshipType RelationshipType,
    bool IsConverted,
    DateTime? ConvertedAtUtc,
    Guid? ConvertedAccountId,
    Guid? ConvertedContactId,
    Guid? ConvertedOpportunityId,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    string? CreatedByName);

public class LeadFilters : ListQuery
{
    public LeadStatus? Status { get; set; }
    public Priority? Priority { get; set; }
    public Guid? LeadSourceId { get; set; }
    public Guid? OwnerIdEq { get; set; }
    public LeadQualification? Qualification { get; set; }

    /// <summary>Leads whose follow-up is missing or already in the past.</summary>
    public bool NeedsFollowUp { get; set; }

    public DateTime? FollowUpFromUtc { get; set; }
    public DateTime? FollowUpToUtc { get; set; }

    /// <summary>Tab counters: total, mine and needs-follow-up for the same base filter.</summary>
    public bool IncludeCounts { get; set; }
}

public record LeadTabCounts(int All, int Mine, int NeedsFollowUp);

public class CreateLeadRequest
{
    [Required, StringLength(160)]
    public string FullName { get; set; } = string.Empty;

    public AccountType Type { get; set; } = AccountType.Individual;

    [StringLength(200)]
    public string? CompanyName { get; set; }

    [EmailAddress, StringLength(160)]
    public string? Email { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [StringLength(120)]
    public string? JobTitle { get; set; }

    [StringLength(120)]
    public string? City { get; set; }

    public Guid? LeadSourceId { get; set; }

    [StringLength(120)]
    public string? Channel { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    public LeadQualification Qualification { get; set; } = LeadQualification.Unknown;

    [Range(0, double.MaxValue)]
    public decimal EstimatedValue { get; set; }

    [StringLength(3)]
    public string CurrencyCode { get; set; } = "IRR";

    [Required]
    public Guid OwnerId { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    public DateTime? FollowUpAtUtc { get; set; }

    /// <summary>Link to existing records instead of creating duplicates.</summary>
    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;
}

public class UpdateLeadRequest : CreateLeadRequest
{
    public LeadStatus Status { get; set; } = LeadStatus.New;
}

public class ConvertLeadRequest
{
    /// <summary>
    /// Create (or reuse) the customer and its person. Turn it off to convert the lead into a deal only;
    /// the customer can still be created later from that deal.
    /// </summary>
    public bool CreateCustomer { get; set; } = true;

    /// <summary>Create an opportunity as part of the conversion.</summary>
    public bool CreateOpportunity { get; set; } = true;

    /// <summary>Existing account/contact to reuse. Null means create new ones.</summary>
    public Guid? AccountId { get; set; }

    public Guid? ContactId { get; set; }

    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;

    public string? JobTitle { get; set; }

    public string? OpportunityTitle { get; set; }

    public Guid? StageId { get; set; }

    public DateTime? ExpectedCloseDateUtc { get; set; }

    public string? Notes { get; set; }
}

public record ConvertLeadResult(
    Guid LeadId,
    // AccountId/AccountName are null when the lead was converted into a deal only, so no customer exists.
    Guid? AccountId,
    string? AccountName,
    Guid? ContactId,
    string? ContactName,
    Guid? RelationshipId,
    Guid? OpportunityId,
    string? OpportunityTitle,
    int ActivitiesMoved,
    int NotesMoved,
    int CallsMoved,
    int TasksMoved);
