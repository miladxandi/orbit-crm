using System.ComponentModel.DataAnnotations;

namespace Orbit.Domain.Common;

/// <summary>
/// Base for every CRM record: audit timestamps, creator, and soft deletion.
/// Timestamps are always stored in UTC; the UI renders them in the user's zone.
/// </summary>
public abstract class EntityBase
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public Guid? CreatedById { get; set; }

    public Guid? UpdatedById { get; set; }

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    public Guid? DeletedById { get; set; }
}

/// <summary>Records that carry a human readable label used by search and pickers.</summary>
public interface IDisplayable
{
    string DisplayName { get; }
}

/// <summary>
/// Records owned by exactly one user. Data scope (own / team / all) is applied
/// through this field, so every CRM list behaves the same way.
/// </summary>
public interface IOwned
{
    Guid OwnerId { get; set; }
}
