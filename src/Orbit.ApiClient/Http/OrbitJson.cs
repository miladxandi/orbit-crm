using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.ApiClient.Http;

/// <summary>
/// The one JSON contract shared by every module client: camelCase members, enums as names, nulls
/// omitted from request bodies. It matches <c>Orbit.Api</c>'s controller settings exactly, so a DTO
/// travels between the two projects without a custom converter anywhere.
/// </summary>
public static class OrbitJson
{
    public static JsonSerializerOptions Default { get; } = Create();

    public static JsonSerializerOptions Create() => new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter() }
    };
}
