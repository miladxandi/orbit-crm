using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// A prospect. A lead can already point at an existing Account/Contact: the
/// conversion step then reuses those records instead of creating copies.
/// </summary>
public class Lead : EntityBase, IDisplayable, IOwned
{
    [Required, StringLength(160)]
    public string FullName { get; set; } = string.Empty;

    /// <summary>Individual when the lead is a person, Corporate when it is an organisation.</summary>
    public AccountType Type { get; set; } = AccountType.Individual;

    [StringLength(200)]
    public string? CompanyName { get; set; }

    [StringLength(120)]
    public string? JobTitle { get; set; }

    [EmailAddress, StringLength(160)]
    public string? Email { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [StringLength(120)]
    public string? City { get; set; }

    public Guid? LeadSourceId { get; set; }

    public LeadSource? LeadSource { get; set; }

    /// <summary>Acquisition channel, e.g. "نمایشگاه", "تبلیغات آنلاین".</summary>
    [StringLength(120)]
    public string? Channel { get; set; }

    public LeadStatus Status { get; set; } = LeadStatus.New;

    public LeadQualification Qualification { get; set; } = LeadQualification.Unknown;

    public Priority Priority { get; set; } = Priority.Medium;

    /// <summary>Estimated deal value, kept in its original currency.</summary>
    public decimal EstimatedValue { get; set; }

    [Required, StringLength(3)]
    public string CurrencyCode { get; set; } = Currencies.Default;

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    public DateTime? FollowUpAtUtc { get; set; }

    /// <summary>Existing records to reuse on conversion. Set when the lead matches known data.</summary>
    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    public Guid? ContactId { get; set; }

    public Contact? Contact { get; set; }

    public RelationshipType RelationshipType { get; set; } = RelationshipType.PrimaryContact;

    public bool IsConverted { get; set; }

    public DateTime? ConvertedAtUtc { get; set; }

    public Guid? ConvertedAccountId { get; set; }

    public Guid? ConvertedContactId { get; set; }

    public Guid? ConvertedOpportunityId { get; set; }

    public ICollection<Opportunity> Opportunities { get; set; } = [];

    public string DisplayName => FullName;

    public bool CanConvert => !IsConverted && Status is LeadStatus.Qualified or LeadStatus.Contacted or LeadStatus.New;
}

/// <summary>Configurable sales stage. Probability is the stage default, per-deal value may differ.</summary>
public class PipelineStage : EntityBase
{
    [Required, StringLength(80)]
    public string Name { get; set; } = string.Empty;

    [StringLength(16)]
    public string? Color { get; set; }

    public int Probability { get; set; }

    /// <summary>Terminal stage that books revenue.</summary>
    public bool IsWon { get; set; }

    /// <summary>Terminal stage that closes the deal without revenue.</summary>
    public bool IsLost { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Stage counts toward open pipeline when it is neither won nor lost.</summary>
    public bool IsOpen => !IsWon && !IsLost;

    public ICollection<Opportunity> Opportunities { get; set; } = [];
}

/// <summary>Configurable origin of a lead/customer, editable in Settings.</summary>
public class LeadSource : EntityBase
{
    [Required, StringLength(80)]
    public string Name { get; set; } = string.Empty;

    [StringLength(16)]
    public string? Color { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Supported currency. <see cref="ToDefaultRate"/> is the value of one unit of this
/// currency expressed in the workspace default, so amounts are multiplied by it to
/// compare or total across currencies.
/// </summary>
public class Currency : EntityBase
{
    [Required, StringLength(3)]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(60)]
    public string Name { get; set; } = string.Empty;

    [StringLength(8)]
    public string Symbol { get; set; } = string.Empty;

    /// <summary>Amount in default currency = amount in this currency x this rate.</summary>
    public decimal ToDefaultRate { get; set; } = 1m;

    /// <summary>Smallest stored fraction, e.g. 2 for USD, 0 for IRR.</summary>
    public int MinorUnits { get; set; }

    public bool IsDefault { get; set; }

    public bool IsActive { get; set; } = true;

    public int SortOrder { get; set; }

    public decimal ConvertTo(decimal amount, Currency target)
    {
        if (target.Code == Code) return amount;
        if (target.ToDefaultRate == 0m) throw new DivideByZeroException($"Currency {target.Code} has no rate.");
        return amount * ToDefaultRate / target.ToDefaultRate;
    }
}

public static class Currencies
{
    /// <summary>Iranian Rial is the workspace default.</summary>
    public const string Default = "IRR";
}
