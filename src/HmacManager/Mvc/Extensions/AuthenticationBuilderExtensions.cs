using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using HmacManager.Mvc.Extensions.Internal;
using HmacManager.Policies;

namespace HmacManager.Mvc.Extensions;

/// <summary>
/// A class representing extension methods on an <see cref="AuthenticationBuilder"/>.
/// </summary>
public static class AuthenticationBuilderExtensions
{
    /// <summary>
    /// Adds HmacAuthentication to the <see cref="AuthenticationBuilder"/> with the
    /// configured <see cref="HmacAuthenticationOptions"/>. This method also adds
    /// the implementation for <see cref="HmacManager.Components.IHmacManagerFactory"/> to the DI container.
    /// </summary>
    /// <param name="builder">The calling <see cref="AuthenticationBuilder"/>.</param>
    /// <param name="configureOptions">The configuration action for <see cref="HmacAuthenticationOptions"/>.</param>
    /// <returns>An <see cref="AuthenticationBuilder"/></returns>
    public static AuthenticationBuilder AddHmac(
        this AuthenticationBuilder builder,
        Action<HmacAuthenticationOptions> configureOptions
    )
    {
        var options = new HmacAuthenticationOptions();
        configureOptions.Invoke(options);

        builder.AddHmacScheme(configureOptions);
        builder.Services.AddHmacManager(options.GetOptions());

        return builder;
    }

    /// <summary>
    /// Adds HmacAuthentication to the <see cref="AuthenticationBuilder"/> with the
    /// configured <see cref="IConfigurationSection"/>. This method also adds
    /// the implementation for <see cref="HmacManager.Components.IHmacManagerFactory"/> to the DI container.
    /// </summary>
    /// <param name="builder">The calling <see cref="AuthenticationBuilder"/>.</param>
    /// <param name="configurationSection">The <see cref="IConfigurationSection"/> representing <see cref="HmacPolicy"/> objects for <see cref="HmacManagerOptions"/>.</param>
    /// <returns>An <see cref="AuthenticationBuilder"/></returns>
    public static AuthenticationBuilder AddHmac(
        this AuthenticationBuilder builder,
        IConfigurationSection configurationSection
    )
    {
        var policies = configurationSection.GetPolicySection();

        builder.AddHmacScheme();
        builder.Services.AddHmacManager(new HmacManagerOptions(policies));
        
        return builder;
    }

    /// <summary>
    /// Adds HmacAuthentication to the <see cref="AuthenticationBuilder"/> with the
    /// configured <see cref="IConfigurationSection"/>. This method also adds
    /// the implementation for <see cref="HmacManager.Components.IHmacManagerFactory"/> to the DI container.
    /// </summary>
    /// <param name="builder">The calling <see cref="AuthenticationBuilder"/>.</param>
    /// <param name="configurationSection">The <see cref="IConfigurationSection"/> representing <see cref="HmacPolicy"/> objects for <see cref="HmacManagerOptions"/>.</param>
    /// <param name="events">An instance of <see cref="HmacEvents"/>.</param>
    /// <returns>An <see cref="AuthenticationBuilder"/></returns>
    public static AuthenticationBuilder AddHmac(
        this AuthenticationBuilder builder,
        IConfigurationSection configurationSection,
        HmacEvents events
    )
    {
        var policies = configurationSection.GetPolicySection();

        builder.AddHmacScheme(events);
        builder.Services.AddHmacManager(new HmacManagerOptions(policies));
        
        return builder;
    }

    /// <summary>
    /// Adds an HMAC authentication scheme to the <see cref="AuthenticationBuilder"/>.
    /// </summary>
    /// <param name="builder">The authentication builder to which the scheme will be added.</param>
    /// <param name="configureOptions">A callback to configure the <see cref="HmacAuthenticationOptions"/>.</param>
    /// <remarks>
    /// This method adds a custom HMAC authentication scheme to the authentication system, allowing the use of
    /// HMAC (Hash-based Message Authentication Code) for secure authentication.
    /// </remarks>
    internal static void AddHmacScheme(
        this AuthenticationBuilder builder,
        Action<HmacAuthenticationOptions> configureOptions
    ) => builder.AddScheme<HmacAuthenticationOptions, HmacAuthenticationHandler>(
            HmacAuthenticationDefaults.AuthenticationScheme,
            HmacAuthenticationDefaults.AuthenticationScheme,
            configureOptions
        );

    /// <summary>
    /// Adds an HMAC authentication scheme to the <see cref="AuthenticationBuilder"/>.
    /// </summary>
    /// <param name="builder">The authentication builder to which the scheme will be added.</param>
    /// <param name="events">Optional events for the HMAC authentication scheme.</param>
    /// <remarks>
    /// The handler takes its policies from the services <c>AddHmacManager</c> registers, so only the
    /// events are set here. They are set on the instance ASP.NET Core supplies: an options object
    /// created in the delegate would be discarded, and its events with it.
    /// </remarks>
    internal static void AddHmacScheme(
        this AuthenticationBuilder builder,
        HmacEvents? events = null
    ) => builder.AddHmacScheme(options => options.Events = events ?? new HmacEvents());
}