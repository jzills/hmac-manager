using HmacManager.Headers;
using HmacManager.Schemes;

namespace HmacManager.Components;

/// <summary>
/// A class responsible for creating hmacs.
/// </summary> 
public class HmacFactory : IHmacFactory
{
    /// <summary>
    /// An implementation of <see cref="IHmacSignatureProvider"/>. 
    /// </summary>
    protected readonly IHmacSignatureProvider Provider;

    /// <summary>
    /// Creates an instance of <see cref="HmacFactory"/>.
    /// </summary>
    /// <param name="provider">The provider to compute hmac signatures.</param>
    public HmacFactory(IHmacSignatureProvider provider) => Provider = provider;

    /// <summary>
    /// Whether the signatures are made over an application's own signing content.
    /// </summary>
    internal bool HasCustomSigningContent => Provider is HmacSignatureProvider { HasCustomSigningContent: true };

    /// <summary>
    /// Creates an hmac from a http request, optionally based on a specified header scheme.
    /// </summary>
    /// <param name="request">A http request message.</param>
    /// <param name="policy">A policy.</param> 
    /// <param name="scheme">An optional header scheme.</param>
    /// <param name="signingFormat">The layout of the signing content, 1 or 2.</param>
    /// <returns></returns>
    public Task<Hmac> CreateAsync(HttpRequestMessage request, string policy, Scheme? scheme = null, int signingFormat = 2)
    {
        ArgumentNullException.ThrowIfNull(request, nameof(request));

        return CreateInstance(new HmacBuilder(request, policy, scheme, signingFormat));
    }

    /// <summary>
    /// Creates an hmac from a http request and partial hmac.
    /// </summary>
    /// <param name="request">A http request message.</param>
    /// <param name="hmac">A partial hmac.</param>
    /// <returns></returns>
    public Task<Hmac> CreateAsync(HttpRequestMessage request, HmacPartial? hmac)
    {
        ArgumentNullException.ThrowIfNull(hmac, nameof(hmac));
        ArgumentNullException.ThrowIfNull(request, nameof(request));

        return CreateInstance(new HmacBuilder(request, hmac));
    }

    private Task<Hmac> CreateInstance(HmacBuilder builder) => builder.BuildAsync(Provider);
}