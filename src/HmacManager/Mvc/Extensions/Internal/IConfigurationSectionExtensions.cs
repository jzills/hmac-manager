using System.Configuration;
using Microsoft.Extensions.Configuration;
using HmacManager.Mvc.Configuration;
using HmacManager.Policies;

namespace HmacManager.Mvc.Extensions.Internal;

/// <summary>
/// Provides extension methods for <see cref="IConfigurationSection"/> to facilitate retrieving and building HMAC policies.
/// </summary>
internal static class IConfigurationSectionExtensions
{
    /// <summary>
    /// Retrieves and builds a collection of HMAC policies from a configuration section.
    /// </summary>
    /// <param name="configurationSection">The <see cref="IConfigurationSection"/> containing the policy configuration.</param>
    /// <returns>A <see cref="HmacPolicyCollection"/> containing the built HMAC policies.</returns>
    /// <exception cref="ConfigurationErrorsException">
    /// Thrown if no policies could be bound from the configuration section.
    /// </exception>
    /// <remarks>
    /// This method attempts to bind the configuration section to a list of <see cref="HmacPolicyConfigurationSection"/> objects.
    /// It then builds and adds the policies to a <see cref="HmacPolicyCollection"/>. If the section is empty or no valid
    /// policies can be found, a <see cref="ConfigurationErrorsException"/> is thrown.
    /// </remarks>
    internal static HmacPolicyCollection GetPolicySection(this IConfigurationSection configurationSection)
    {
        var policiesToBuild = configurationSection.Get<List<HmacPolicyConfigurationSection>>();
        if (policiesToBuild?.Count > 0)
        {
            var policies = new HmacPolicyCollection();
            foreach (var policy in policiesToBuild)
            {
                var configBuilder = new HmacPolicyConfigurationBuilder(policy);
                policies.Add(configBuilder.Build(policy.Name));
            }

            return policies;
        }
        else
        {
            throw new ConfigurationErrorsException($"No policies could be bound from the configuration section: \"{configurationSection.Key}\"");
        }
    }

    /// <summary>
    /// Builds the policy set from a section that is allowed to hold none.
    /// </summary>
    /// <param name="configurationSection">The configuration section containing the policies.</param>
    /// <returns>The policies, or an empty collection if the section is explicitly an empty array.</returns>
    /// <exception cref="ConfigurationErrorsException">
    /// Thrown when the section is missing, which is what a file that is briefly unreadable looks like
    /// too, so it cannot be taken to mean that every policy was removed.
    /// </exception>
    internal static HmacPolicyCollection GetPolicySectionOrEmpty(this IConfigurationSection configurationSection) =>
        configurationSection.IsExplicitlyEmpty()
            ? new HmacPolicyCollection()
            : configurationSection.GetPolicySection();

    /// <summary>
    /// Whether the section is present and holds nothing, as <c>"HmacManager": []</c> does.
    /// </summary>
    /// <remarks>
    /// The JSON provider records an empty array as an empty string from .NET 10 on. On .NET 8 it
    /// records <c>null</c>, which reads the same as a missing section, so there an empty array still
    /// counts as missing.
    /// </remarks>
    private static bool IsExplicitlyEmpty(this IConfigurationSection configurationSection) =>
        configurationSection.Value is { Length: 0 } && !configurationSection.GetChildren().Any();
}
