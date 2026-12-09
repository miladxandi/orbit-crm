using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using Orbit.Application.Common;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

/// <summary>
/// JSON used for tool arguments and structured results. Two settings matter for a model reading the
/// output: enums travel as their names, not their numbers, and the encoder leaves Persian text as
/// readable characters instead of <c>é</c> escapes.
/// </summary>
public static class OrbitMcpJson
{
    /// <summary>Copied from the SDK defaults so its type-info resolver stays attached.</summary>
    public static readonly JsonSerializerOptions Options = new(McpJsonUtilities.DefaultOptions)
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>
/// Shared plumbing for the tool classes. Every tool ends in an <c>I*Service</c> call, and each of those
/// services already checks its own permission code and narrows rows to the caller's data scope, so a
/// tool never repeats that work — it only translates loose JSON arguments into a typed request.
/// </summary>
public abstract class OrbitMcpTools
{
    /// <summary>A list tool is read straight into a model context, so it starts small and caps hard.</summary>
    public const int DefaultPageSize = 10;

    public const int MaxPageSize = 50;

    protected OrbitMcpTools(ICurrentUser current) => Current = current;

    protected ICurrentUser Current { get; }

    protected Guid ActorId => Current.UserId ?? throw new ForbiddenException("نشست کاربری فعال نیست.");

    /// <summary>Optional enum given by name, case-insensitive. Null passes through as "not filtered".</summary>
    protected static TEnum? OptionalEnum<TEnum>(string? raw, string argName)
        where TEnum : struct, Enum
    {
        var text = Optional(raw);
        if (text is null) return null;
        if (Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;

        throw BadValue(argName, text, Enum.GetNames<TEnum>());
    }

    /// <summary>Required enum given by name, with the value the record already carries as the fallback.</summary>
    protected static TEnum RequiredEnum<TEnum>(string? raw, TEnum fallback, string argName)
        where TEnum : struct, Enum
        => OptionalEnum<TEnum>(raw, argName) ?? fallback;

    protected static Guid? OptionalGuid(string? raw, string argName)
    {
        var text = Optional(raw);
        if (text is null) return null;
        if (Guid.TryParse(text, out var parsed)) return parsed;
        throw new DomainRuleException($"{argName} must be a GUID.", "bad_argument");
    }

    protected static Guid RequiredGuid(string? raw, string argName)
        => OptionalGuid(raw, argName)
           ?? throw new DomainRuleException($"{argName} is required.", "bad_argument");

    /// <summary>
    /// A date-time as ISO-8601. A value without an offset is read as UTC, because that is what the
    /// stored records use; the caller converts from the Jalali calendar before asking.
    /// </summary>
    protected static DateTime? OptionalUtc(string? raw, string argName)
    {
        var text = Optional(raw);
        if (text is null) return null;
        if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out var parsed))
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);

        throw new DomainRuleException(
            $"{argName} must be an ISO-8601 date-time, e.g. 2026-12-08T06:30:00Z. Got \"{text}\".", "bad_argument");
    }

    protected static DateTime RequiredUtc(string? raw, string argName)
        => OptionalUtc(raw, argName) ?? throw new DomainRuleException($"{argName} is required.", "bad_argument");

    protected static DateOnly? OptionalDate(string? raw, string argName)
    {
        var instant = OptionalUtc(raw, argName);
        return instant is null ? null : DateOnly.FromDateTime(instant.Value);
    }

    protected static string RequiredText(string? raw, string argName)
        => Optional(raw) ?? throw new DomainRuleException($"{argName} is required.", "bad_argument");

    protected static string? Optional(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    protected static int Page(int? page) => Math.Max(1, page ?? 1);

    /// <summary>Sort direction: the API accepts only asc or desc, empty keeps the caller's default.</summary>
    protected static string DirArg(string? raw, string fallback = "desc")
    {
        var text = Optional(raw);
        if (text is null) return fallback;
        if (text is "asc" or "desc") return text;
        throw new DomainRuleException($"dir must be asc or desc. Got \"{text}\".", "bad_argument");
    }

    protected static int Size(int? pageSize)
        => pageSize is null ? DefaultPageSize : Math.Clamp(pageSize.Value, 1, MaxPageSize);

    /// <summary>
    /// Trims every writable string on a request object and turns a blank into null. Without this an
    /// agent that omits a field as "" writes an empty cell, which the UI then renders as a value.
    /// Runs before <see cref="Validate"/> so a blank required field reports as missing, not as empty.
    /// </summary>
    protected static void NormalizeStrings(object model)
    {
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType != typeof(string) || !property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;

            var value = (string?)property.GetValue(model);
            property.SetValue(model, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
        }
    }

    /// <summary>
    /// Runs the DataAnnotations the request classes already carry, so a bad payload gets the same
    /// Persian field message the web form gets instead of a database failure.
    /// </summary>
    protected static void Validate(object model)
    {
        var failures = new List<ValidationResult>();
        if (Validator.TryValidateObject(model, new ValidationContext(model), failures, validateAllProperties: true))
            return;

        var details = failures
            .Select(f => f.MemberNames is { } names && names.Any()
                ? $"{string.Join(",", names)}: {f.ErrorMessage}"
                : f.ErrorMessage)
            .Where(m => m is not null);

        throw new DomainRuleException(string.Join(" | ", details), "validation_failed");
    }

    private static DomainRuleException BadValue(string argName, string given, IReadOnlyCollection<string> allowed)
        => new($"{argName} must be one of: {string.Join(", ", allowed)}. Got \"{given}\".", "bad_argument");
}
