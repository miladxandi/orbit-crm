using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Orbit.ApiClient.Http;

/// <summary>
/// Turns a filter object into the query string the API expects. Every controller binds its filter
/// <c>[FromQuery]</c> by property name and enums arrive as their names, so the client mirrors the
/// property names exactly instead of inventing short aliases. One reflection pass per filter type,
/// cached, which keeps fourteen filter classes to a single helper.
/// </summary>
public static class QueryBuilder
{
    private static readonly ConcurrentDictionary<Type, PropertyDescriptor[]> Cache = new();

    /// <summary>Adds every readable scalar property of <paramref name="filter"/>, skipping nulls.</summary>
    public static string Append(string url, object? filter)
    {
        if (filter is null) return url;

        var sb = new StringBuilder(url);
        var separator = url.IndexOf('?') >= 0 ? '&' : '?';
        var descriptors = Describe(filter.GetType());

        foreach (var descriptor in descriptors)
        {
            object? value;
            try
            {
                value = descriptor.Get(filter);
            }
            catch (TargetInvocationException)
            {
                continue; // a computed property that throws is never a filter criterion
            }

            if (value is null) continue;
            if (value is "") continue; // an empty search term means "no filter", not "match nothing"

            sb.Append(separator).Append(Uri.EscapeDataString(descriptor.Name)).Append('=')
                .Append(Escape(Value(value)));
            separator = '&';
        }

        return sb.ToString();
    }

    /// <summary>Adds hand-picked values, for endpoints whose parameters are not a filter object.</summary>
    public static string AppendValues(string url, params (string Name, object? Value)[] values)
    {
        var sb = new StringBuilder(url);
        var separator = url.IndexOf('?') >= 0 ? '&' : '?';

        foreach (var (name, value) in values)
        {
            if (value is null) continue;
            if (value is "") continue;

            sb.Append(separator).Append(Uri.EscapeDataString(name)).Append('=').Append(Escape(Value(value)));
            separator = '&';
        }

        return sb.ToString();
    }

    /// <summary>The single value formatter: names for enums, round-trip for instants, ISO for dates.</summary>
    public static string Value(object value)
    {
        switch (value)
        {
            case string s:
                return s;
            case bool b:
                return b ? "true" : "false";
            case Guid g:
                return g.ToString("D");
            case DateTime dt:
                return Instant(dt);
            case DateTimeOffset dto:
                return dto.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
            case DateOnly d:
                return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case Enum e:
                return e.ToString();
            case IEnumerable<Guid> ids:
                return string.Join(",", ids);
            case IFormattable f:
                return f.ToString(null, CultureInfo.InvariantCulture);
            default:
                return value.ToString() ?? string.Empty;
        }
    }

    /// <summary>
    /// A query value is never inserted raw: <c>&amp;</c>, <c>+</c> and <c>#</c> in a search term would
    /// otherwise re-cut the query string, and <see cref="Uri.EscapeDataString"/> also covers the
    /// <c>:</c> of an ISO instant. The API decodes before binding, so nothing is lost.
    /// </summary>
    private static string Escape(string value) => Uri.EscapeDataString(value);

    /// <summary>
    /// A query-string instant, deliberately without the <c>Z</c> or offset suffix: the simple model
    /// binder parses query values with no <see cref="DateTimeStyles"/>, so a trailing <c>Z</c> makes
    /// <c>DateTime.Parse</c> shift the value into the server's local zone and silently move every
    /// <c>*Utc</c> window. The bare UTC wall-clock time binds to the instant the caller meant.
    /// </summary>
    private static string Instant(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => value
        };

        return utc.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
    }

    private static PropertyDescriptor[] Describe(Type type) => Cache.GetOrAdd(type, static t =>
    {
        var list = new List<PropertyDescriptor>();

        foreach (var property in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0) continue;
            if (property.GetMethod is null) continue;
            if (!IsSupported(property.PropertyType)) continue;

            list.Add(new PropertyDescriptor(property.Name, property.GetValue));
        }

        return [.. list];
    });

    /// <summary>
    /// Scalars plus the one collection shape the filters use. Everything else is body-only
    /// (<c>ContactIds</c>, <c>ContactRoles</c>) and must not leak into the query string.
    /// </summary>
    private static bool IsSupported(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;

        if (underlying == typeof(string) || underlying == typeof(object)) return true;
        if (underlying.IsPrimitive || underlying.IsEnum) return true;
        if (underlying == typeof(Guid) || underlying == typeof(DateTime) || underlying == typeof(DateOnly)
            || underlying == typeof(DateTimeOffset) || underlying == typeof(decimal) || underlying == typeof(TimeSpan))
            return true;

        if (underlying.IsGenericType)
        {
            var definition = underlying.GetGenericTypeDefinition();
            if (definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(IDictionary<,>)
                || definition == typeof(Dictionary<,>) || definition == typeof(IReadOnlyList<>)
                || definition == typeof(List<>) || definition == typeof(IEnumerable<>))
                return ElementGuid(underlying);
        }

        if (underlying.IsArray) return ElementGuid(underlying);

        return false;
    }

    private static bool ElementGuid(Type type)
    {
        var args = type.GetGenericArguments();
        return args.Length == 1 && args[0] == typeof(Guid);
    }

    private sealed record PropertyDescriptor(string Name, Func<object, object?> Get);
}
