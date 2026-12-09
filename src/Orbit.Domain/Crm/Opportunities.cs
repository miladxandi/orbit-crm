using System.ComponentModel.DataAnnotations;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;

namespace Orbit.Domain.Crm;

/// <summary>
/// A sales opportunity. One customer can have many. Value is stored in its own
/// currency; pipeline totals are converted to the workspace default.
/// </summary>
public class Opportunity : EntityBase, IDisplayable, IOwned
{
    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    public Guid? AccountId { get; set; }

    public Account? Account { get; set; }

    /// <summary>Originating lead, preserved after conversion so history survives.</summary>
    public Guid? LeadId { get; set; }

    public Lead? Lead { get; set; }

    public Guid StageId { get; set; }

    public PipelineStage? Stage { get; set; }

    public Guid OwnerId { get; set; }

    public User? Owner { get; set; }

    public Guid? LeadSourceId { get; set; }

    public LeadSource? LeadSource { get; set; }

    public decimal Amount { get; set; }

    [Required, StringLength(3)]
    public string CurrencyCode { get; set; } = Currencies.Default;

    /// <summary>0-100. Seeded from the stage, editable per deal.</summary>
    public int Probability { get; set; }

    public DateTime? ExpectedCloseDateUtc { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    public OpportunityStatus Status { get; set; } = OpportunityStatus.Open;

    [StringLength(4000)]
    public string? Description { get; set; }

    /// <summary>Concrete next step the owner committed to.</summary>
    [StringLength(500)]
    public string? NextAction { get; set; }

    public DateTime? NextActionDateUtc { get; set; }

    [StringLength(1000)]
    public string? Competitors { get; set; }

    [StringLength(500)]
    public string? LostReason { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>Amount x probability, in the deal's own currency.</summary>
    public decimal WeightedAmount => Math.Round(Amount * Probability / 100m, 2, MidpointRounding.AwayFromZero);

    public bool IsOpen => Status == OpportunityStatus.Open;

    public ICollection<OpportunityContact> Contacts { get; set; } = [];

    public string DisplayName => Title;

    /// <summary>
    /// Moves the deal to a stage and applies the stage semantics: probability,
    /// open/won/lost status and the closing timestamp.
    /// </summary>
    public void MoveToStage(PipelineStage stage, DateTime utcNow, bool applyStageProbability = true)
    {
        ArgumentNullException.ThrowIfNull(stage);

        StageId = stage.Id;
        if (applyStageProbability) Probability = stage.Probability;

        if (stage.IsWon)
        {
            Probability = 100;
            Status = OpportunityStatus.Won;
            LostReason = null;
        }
        else if (stage.IsLost)
        {
            Probability = 0;
            Status = OpportunityStatus.Lost;
        }
        else
        {
            Status = OpportunityStatus.Open;
            LostReason = null;
        }

        ClosedAtUtc = Status == OpportunityStatus.Open ? null : utcNow;
    }

    public void SetProbability(int value)
    {
        if (value is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(value), "احتمال باید بین ۰ و ۱۰۰ باشد.");
        Probability = value;
    }

    public void MarkLost(string reason, DateTime utcNow, PipelineStage lostStage)
    {
        MoveToStage(lostStage, utcNow);
        LostReason = string.IsNullOrWhiteSpace(reason) ? "بدون دلیل ثبت‌شده" : reason.Trim();
    }
}

/// <summary>
/// A person on the buying committee of one deal. Referencing the relationship
/// keeps the role tied to the company the deal is with.
/// </summary>
public class OpportunityContact : EntityBase
{
    public Guid OpportunityId { get; set; }

    public Opportunity? Opportunity { get; set; }

    public Guid ContactId { get; set; }

    public Contact? Contact { get; set; }

    /// <summary>The company link this committee seat comes from.</summary>
    public Guid? RelationshipId { get; set; }

    public AccountContactRelationship? Relationship { get; set; }

    /// <summary>Role inside this specific deal, e.g. "final budget approval".</summary>
    [StringLength(120)]
    public string? DealRole { get; set; }

    public bool IsDecisionMaker { get; set; }

    public bool IsBlocker { get; set; }
}
