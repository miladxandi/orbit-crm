using System.Globalization;
using System.Text.Json;

namespace Orbit.Infrastructure.Messaging;

/// <summary>
/// Reading a provider response without assuming a field exists, is the right type, or stays in one shape
/// between routes. Both services have been seen to answer the same concept as a number on one endpoint and
/// a string on another, so every caller goes through here instead of discovering it in production.
/// </summary>
internal static class JsonRead
{
    public static JsonElement? Child(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
           value.ValueKind != JsonValueKind.Null && value.ValueKind != JsonValueKind.Undefined
            ? value
            : null;

    public static string? String(JsonElement parent, string name)
        => Child(parent, name) is { } child ? AsString(child) : null;

    public static int? Int(JsonElement parent, string name)
        => Child(parent, name) is { } child ? AsInt(child) : null;

    public static long? Long(JsonElement parent, string name)
        => Child(parent, name) is { } child ? AsLong(child) : null;

    public static decimal? Decimal(JsonElement parent, string name)
        => Child(parent, name) is { } child ? AsDecimal(child) : null;

    public static bool? Bool(JsonElement parent, string name)
        => Child(parent, name) is { } child && child.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? child.ValueKind != JsonValueKind.False
            : null;

    public static string? AsString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    public static int? AsInt(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number when element.TryGetInt32(out var i) => i,
        JsonValueKind.Number => (int)Math.Round(element.GetDouble(), MidpointRounding.AwayFromZero),
        JsonValueKind.String when int.TryParse(element.GetString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    public static long? AsLong(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number when element.TryGetInt64(out var i) => i,
        JsonValueKind.Number => (long)Math.Round(element.GetDouble()),
        JsonValueKind.String when long.TryParse(element.GetString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    /// <summary>A price arrives as <c>3.5</c> on one route and <c>"3.50"</c> on another.</summary>
    public static decimal? AsDecimal(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => decimal.TryParse(element.GetRawText(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var exact) ? exact : (decimal)element.GetDouble(),
        JsonValueKind.String when decimal.TryParse(element.GetString(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    /// <summary>Every element of an array, projected, or empty when the node is not an array.</summary>
    public static IReadOnlyList<T> List<T>(JsonElement parent, string name, Func<JsonElement, T> project)
    {
        if (Child(parent, name) is not { ValueKind: JsonValueKind.Array } array) return [];

        var items = new List<T>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray()) items.Add(project(item));
        return items;
    }
}
