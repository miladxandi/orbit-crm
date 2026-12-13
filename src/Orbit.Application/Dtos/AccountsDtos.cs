using System.ComponentModel.DataAnnotations;
using Orbit.Domain;
using Orbit.Application.Common;

namespace Orbit.Application.Dtos;

public record AccountListItemDto(
    Guid Id,
    string Name,
    AccountType Type,
    AccountStatus Status,
    string? Website,
    string? Email,
    string? Phone,
    string? Industry,
    Guid OwnerId,
    string OwnerName,
    int LinkedPeople,
    decimal LifetimeRevenue,
    decimal OpenPipeline,
    DateTime? LastInteractionUtc,
    DateTime CreatedAtUtc);

public record RelationshipDto(
    Guid Id,
    Guid AccountId,
    string AccountName,
    AccountType AccountType,
    Guid ContactId,
    string ContactName,
    string JobTitle,
    RelationshipType RelationshipType,
    RelationshipStatus Status,
    bool IsPrimaryContact,
    bool CanApproveBudget,
    string? Notes,
    DateTime? StartDateUtc,
    DateTime? EndDateUtc,
    string? Email,
    string? Phone);

public record AccountDto(
    Guid Id,
    string Name,
    AccountType Type,
    AccountStatus Status,
    string? Industry,
    string? Website,
    string? Phone,
    string? Email,
    string? City,
    string? Address,
    string? NationalId,
    string? EmployeeRange,
    string? TaxId,
    Guid? LeadSourceId,
    string? LeadSourceName,
    Guid OwnerId,
    string OwnerName,
    string? Notes,
    DateTime? CustomerSinceUtc,
    Guid? ConvertedFromLeadId,
    decimal LifetimeRevenue,
    decimal OpenPipeline,
    decimal ClosedDeals,
    int OpenDealCount,
    DateTime? LastInteractionUtc,
    IReadOnlyList<RelationshipDto> People,
    IReadOnlyList<OpportunityListItemDto> Opportunities,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public class AccountFilters : ListQuery
{
    public AccountType? Type { get; set; }
    public AccountStatus? Status { get; set; }
    public Guid? LeadSourceId { get; set; }
    public bool IncludeCounts { get; set; }
}

public record AccountTabCounts(int All, int Corporate, int Individual, int Active);

public class CreateAccountRequest
{
    [Required, StringLength(200)]
    public string Name { get; set; } = string.Empty;

    public AccountType Type { get; set; } = AccountType.Corporate;

    public AccountStatus Status { get; set; } = AccountStatus.Prospect;

    [StringLength(120)]
    public string? Industry { get; set; }

    [StringLength(120)]
    public string? Website { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [EmailAddress, StringLength(160)]
    public string? Email { get; set; }

    [StringLength(120)]
    public string? City { get; set; }

    [StringLength(300)]
    public string? Address { get; set; }

    [StringLength(32)]
    public string? NationalId { get; set; }

    [StringLength(40)]
    public string? EmployeeRange { get; set; }

    [StringLength(40)]
    public string? TaxId { get; set; }

    public Guid? LeadSourceId { get; set; }

    public Guid? OwnerId { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }
}

public class UpdateAccountRequest : CreateAccountRequest;

public class CreateContactRequest
{
    [Required, StringLength(100)]
    public string FirstName { get; set; } = string.Empty;

    [Required, StringLength(100)]
    public string LastName { get; set; } = string.Empty;

    [EmailAddress, StringLength(160)]
    public string? Email { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [StringLength(40)]
    public string? Mobile { get; set; }

    [StringLength(120)]
    public string? City { get; set; }

    [StringLength(120)]
    public string? PreferredChannel { get; set; }

    [StringLength(80)]
    public string? TimeZoneId { get; set; }

    public Guid? OwnerId { get; set; }

    public Guid? LeadSourceId { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    /// <summary>Optional first company link, created in the same transaction.</summary>
    public Guid? AccountId { get; set; }

    [StringLength(120)]
    public string? JobTitle { get; set; }

    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;
}

public class UpdateContactRequest : CreateContactRequest;

public class UpsertRelationshipRequest
{
    [Required]
    public Guid ContactId { get; set; }

    [Required]
    public Guid AccountId { get; set; }

    [Required, StringLength(120)]
    public string JobTitle { get; set; } = string.Empty;

    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;

    public RelationshipStatus Status { get; set; } = RelationshipStatus.Active;

    public bool IsPrimaryContact { get; set; }

    public bool CanApproveBudget { get; set; }

    [StringLength(1000)]
    public string? Notes { get; set; }

    public DateTime? StartDateUtc { get; set; }

    public DateTime? EndDateUtc { get; set; }
}

public class ContactFilters : ListQuery
{
    public Guid? AccountId { get; set; }
    public RelationshipType? RelationshipType { get; set; }
    public bool OnlyKeyContacts { get; set; }
    public bool RecentlyAdded { get; set; }
    public bool IncludeCounts { get; set; }
}

public record ContactListItemDto(
    Guid Id,
    string FirstName,
    string LastName,
    string FullName,
    string? Email,
    string? Phone,
    string? Mobile,
    Guid OwnerId,
    string OwnerName,
    /// <summary>Primary company label: "Company · Job title".</summary>
    string? CompanyLabel,
    RelationshipType? PrimaryRelationship,
    int CompanyCount,
    DateTime CreatedAtUtc);

public record ContactDto(
    Guid Id,
    string FirstName,
    string LastName,
    string FullName,
    string? Email,
    string? Phone,
    string? Mobile,
    string? City,
    string? PreferredChannel,
    string? TimeZoneId,
    Guid OwnerId,
    string OwnerName,
    Guid? LeadSourceId,
    string? LeadSourceName,
    string? Notes,
    DateTime? BirthdayUtc,
    Guid? ConvertedFromLeadId,
    IReadOnlyList<RelationshipDto> Companies,
    IReadOnlyList<OpportunityListItemDto> Opportunities,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public record ContactTabCounts(int All, int KeyContacts, int RecentlyAdded);

/// <summary>What a node of the relationship map is. The map always alternates: company → person → company.</summary>
public enum NetworkNodeKind
{
    Account = 1,
    Contact = 2
}

/// <summary>
/// One node of the relationship map. <c>Links</c> is the degree inside the drawing — except on the focus node,
/// where it is every relationship row that exists, capped or not, so the record in the middle is never made to
/// look smaller than it is.
/// </summary>
public record NetworkNodeDto(
    Guid Id,
    NetworkNodeKind Kind,
    string Name,
    /// <summary>Job title for a person, industry for a company.</summary>
    string? Detail,
    bool IsFocus,
    bool IsPrimary,
    bool CanApproveBudget,
    /// <summary>The role this node plays next to the focus record; null on the far ring, where the role belongs to the link that got us there.</summary>
    RelationshipType? Role,
    RelationshipStatus Status,
    int Links);

/// <summary>A link between two nodes, carrying what the relationship row knows about it.</summary>
public record NetworkEdgeDto(
    Guid From,
    Guid To,
    RelationshipType Role,
    RelationshipStatus Status,
    /// <summary>The title written on the link, which is per company and not per person.</summary>
    string? JobTitle);

/// <summary>
/// The two hops around one record: its direct links, plus the records on the far side of each of those links.
/// The second ring is the entire reason this shape exists — it is where a warm path to a company we already
/// sell to shows up, and a far node reached from two near nodes is the strongest signal in the map.
/// </summary>
public record RelationshipNetworkDto(
    Guid FocusId,
    NetworkNodeKind FocusKind,
    IReadOnlyList<NetworkNodeDto> Nodes,
    IReadOnlyList<NetworkEdgeDto> Edges,
    /// <summary>Rows the size caps dropped, from either ring, so a page can admit the map is not the whole truth.
    /// Records outside the viewer's scope are not counted here — they are simply absent.</summary>
    int Omitted);
