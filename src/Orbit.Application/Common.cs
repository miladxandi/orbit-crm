using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Application.Common;

public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public bool HasNext => Page < TotalPages;
}

/// <summary>Shared list parameters: paging, sorting, free text and scope tabs.</summary>
public class ListQuery
{
    public const int MaxPageSize = 200;

    [Range(1, 100_000)]
    public int Page { get; set; } = 1;

    [Range(1, MaxPageSize)]
    public int PageSize { get; set; } = 25;

    /// <summary>Property name; the service maps it to a column and rejects unknown values.</summary>
    public string? Sort { get; set; }

    /// <summary>asc | desc. The empty form is allowed so an omitted query value keeps the default.</summary>
    [RegularExpression("^(asc|desc)?$", ErrorMessage = "جهت مرتب‌سازی باید asc یا desc باشد.")]
    public string Dir { get; set; } = "desc";

    public string? Q { get; set; }

    public Guid? OwnerId { get; set; }

    /// <summary>True to restrict to records owned by the caller ("My leads" tab).</summary>
    public bool OnlyMine { get; set; }

    public int Skip => (Math.Max(Page, 1) - 1) * PageSize;
}

/// <summary>Identity of the caller, available to services and the UI alike.</summary>
public interface ICurrentUser
{
    Guid? UserId { get; }
    string UserName { get; }
    string DisplayName { get; }
    UserRole Role { get; }
    bool IsAuthenticated { get; }
    DataScope Scope { get; }
    IReadOnlyCollection<Guid> TeamOwnerIds { get; }
    bool Has(string permission);
}

/// <summary>
/// A client whose identity comes from a token store that may still be restoring (localStorage,
/// keychain). A guarded page awaits this before it renders, so a refresh does not answer "signed out"
/// while the read is still in flight.
/// </summary>
public interface IRestoringCurrentUser
{
    Task RestoreAsync(CancellationToken ct = default);
}

/// <summary>
/// The seam between the interface and wherever a client keeps its bearer tokens. The UI needs to read
/// the refresh token once, at sign-out, and to clear the session; it must not know the storage.
/// </summary>
public interface ISignedInSession
{
    Task<string?> PeekRefreshTokenAsync(CancellationToken ct = default);

    /// <summary>Hands a successful login to whatever storage the host chose (memory, localStorage, keychain).</summary>
    Task SaveAsync(LoginResponseDto login, CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);
}

/// <summary>Thrown for rule violations that must surface as a 400 with a Persian message.</summary>
public class DomainRuleException(string message, string? code = null) : Exception(message)
{
    public string Code { get; } = code ?? "rule_violation";
}

/// <summary>Thrown when a record is missing or hidden from the caller; maps to 404.</summary>
public class NotFoundException(string entity, object key)
    : Exception($"{entity} با کلید {key} پیدا نشد.")
{
    public string Entity { get; } = entity;
    public object Key { get; } = key;
}

/// <summary>Thrown when the caller lacks a permission or the data scope; maps to 403.</summary>
public class ForbiddenException(string message = "Access denied.") : Exception(message);

public record MoneyDto(decimal Amount, string CurrencyCode, string? Symbol = null)
{
    /// <summary>Same amount expressed in the workspace default currency.</summary>
    public decimal AmountInDefault { get; init; }
}

/// <summary>Labelled value used by charts, funnels and stage summaries.</summary>
public record ChartPoint(string Label, decimal Value, int? Count = null, string? Color = null);

public record NameValue(string Label, string Value);

[JsonConverter(typeof(JsonStringEnumConverter<CallOutcome>))]
public enum ExportFormat
{
    Csv = 1,
    Excel = 2
}
