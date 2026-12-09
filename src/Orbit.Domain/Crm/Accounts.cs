using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// A customer: either a company (Corporate) or a natural person (Individual).
/// People are never stored inside an account; they are Contacts linked through
/// <see cref="AccountContactRelationship"/> so one person can hold several roles
/// across several companies without duplicate records.
/// </summary>
public class Account : EntityBase, IDisplayable, IOwned
{
    [Required, StringLength(200)]
    public string Name { get; set; } = string.Empty;

    public AccountType Type { get; set; } = AccountType.Corporate;

    public AccountStatus Status { get; set; } = AccountStatus.Prospect;

    [StringLength(120)]
    public string? Industry { get; set; }

    [StringLength(120)]
    public string? Website { get; set; }

    [StringLength(60)]
    public string? Phone { get; set; }

    [EmailAddress, StringLength(160)]
    public string? Email { get; set; }

    [StringLength(120)]
    public string? City { get; set; }

    [StringLength(300)]
    public string? Address { get; set; }

    /// <summary>National ID / company registration number. Used to deduplicate companies.</summary>
    [StringLength(32)]
    public string? NationalId { get; set; }

    /// <summary>Employee count bucket, e.g. "120-200".</summary>
    [StringLength(40)]
    public string? EmployeeRange { get; set; }

    [StringLength(40)]
    public string? TaxId { get; set; }

    public Guid? LeadSourceId { get; set; }

    public LeadSource? LeadSource { get; set; }

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    /// <summary>Accounting date of the first won deal; set on conversion.</summary>
    public DateTime? CustomerSinceUtc { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    /// <summary>Lead this account was created from, kept so history is never lost.</summary>
    public Guid? ConvertedFromLeadId { get; set; }

    public ICollection<AccountContactRelationship> Relationships { get; set; } = [];

    public ICollection<Opportunity> Opportunities { get; set; } = [];

    public string DisplayName => Name;
}

/// <summary>
/// A natural person. Deliberately free of company fields: the company, the job
/// title and the relationship role all live on the link record.
/// </summary>
public class Contact : EntityBase, IDisplayable, IOwned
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

    /// <summary>How this person likes to be reached, e.g. "ایمیل، سپس تلفن".</summary>
    [StringLength(120)]
    public string? PreferredChannel { get; set; }

    [StringLength(80)]
    public string? TimeZoneId { get; set; }

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    public Guid? LeadSourceId { get; set; }

    public LeadSource? LeadSource { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    public DateTime? BirthdayUtc { get; set; }

    public Guid? ConvertedFromLeadId { get; set; }

    public ICollection<AccountContactRelationship> Relationships { get; set; } = [];

    public string FullName => $"{FirstName} {LastName}".Trim();

    public string DisplayName => FullName;

    /// <summary>Companies this person is linked to, active links only.</summary>
    public IEnumerable<Account> AccountsAt(DateTime? asOfUtc = null) => Relationships
        .Where(r => r.Status == RelationshipStatus.Active
                    && (asOfUtc == null || (r.StartDateUtc <= asOfUtc && (r.EndDateUtc == null || r.EndDateUtc >= asOfUtc))))
        .Select(r => r.Account!)
        .Where(a => a is not null);
}

/// <summary>
/// The many-to-many link between a company and a person, carrying the role that
/// person plays for that specific company. This is what keeps "our point of
/// contact" separate from "the decision maker".
/// </summary>
public class AccountContactRelationship : EntityBase
{
    public Guid AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid ContactId { get; set; }

    public Contact? Contact { get; set; }

    /// <summary>Position inside this company only, e.g. "Chief Executive Officer".</summary>
    [Required, StringLength(120)]
    public string JobTitle { get; set; } = string.Empty;

    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;

    public RelationshipStatus Status { get; set; } = RelationshipStatus.Active;

    /// <summary>Exactly one active primary contact per company is expected.</summary>
    public bool IsPrimaryContact { get; set; }

    /// <summary>True when this person can approve spend for the company.</summary>
    public bool CanApproveBudget { get; set; }

    [StringLength(1000)]
    public string? Notes { get; set; }

    public DateTime? StartDateUtc { get; set; }

    public DateTime? EndDateUtc { get; set; }

    public ICollection<OpportunityContact> Opportunities { get; set; } = [];
}
