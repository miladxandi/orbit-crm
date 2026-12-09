using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Orbit.ApiClient;

/// <summary>
/// The <c>appsettings.json</c> shape of <see
/// cref="OrbitApiClientServiceCollectionExtensions.AddOrbitApiClient(IServiceCollection, Action{OrbitClientOptions})"/>,
/// so a host writes its API root in configuration instead of building options in code.
/// </summary>
public static class OrbitApiClientConfigurationExtensions
{
    /// <summary>Configuration section the <see cref="OrbitClientOptions"/> are read from.</summary>
    public const string SectionName = "Orbit:ApiClient";

    /// <summary>
    /// Reads the options from <c>Orbit:ApiClient</c>. A <c>BaseUrl</c> key inside that section — or
    /// <c>Orbit:Api:BaseUrl</c> at the root — is enough to point the client at the API:
    /// <code>"Orbit": { "ApiClient": { "BaseUrl": "https://localhost:7294", "ClientName": "web" } }</code>
    /// </summary>
    public static IServiceCollection AddOrbitApiClient(this IServiceCollection services,
        IConfiguration configuration)
        => services.AddOrbitApiClient(configuration, SectionName);

    /// <summary>Same, with the section named by the host.</summary>
    public static IServiceCollection AddOrbitApiClient(this IServiceCollection services,
        IConfiguration configuration, string sectionName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        var section = configuration.GetSection(sectionName);

        return services.AddOrbitApiClient(options =>
        {
            section.Bind(options);

            var baseUrl = section["BaseUrl"] ?? configuration["Orbit:Api:BaseUrl"];
            if (string.IsNullOrWhiteSpace(baseUrl)) return;

            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var root))
                throw new InvalidOperationException($"'{baseUrl}' ({sectionName}:BaseUrl) is not an absolute URI.");

            options.BaseAddress = root;
        });
    }
}
