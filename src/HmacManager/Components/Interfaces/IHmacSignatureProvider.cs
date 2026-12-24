namespace HmacManager.Components;

/// <summary>
/// An interface representing an <see cref="IHmacSignatureProvider"/>, which
/// handles the computation of hashes and signatures.
/// </summary>
public interface IHmacSignatureProvider
{
    /// <summary>
    /// Computes a signature against a specified signing content.
    /// </summary>
    /// <param name="signingContent">A string representing the constructed content to be signed.</param>
    /// <returns>The signature as it is sent, which starts with <c>2.</c> when the content is in signing format 2.</returns>
    Task<string> ComputeSignatureAsync(string signingContent);

    /// <summary>
    /// Computes signing content for the incoming request.
    /// </summary>
    /// <param name="request">The http request to use for the basis of computation.</param>
    /// <param name="hmac">The date, nonce, names, header values and signing format to compute it from.</param>
    /// <returns>A string representing the computed signing content.</returns>
    Task<string> ComputeSigningContentAsync(
        HttpRequestMessage request,
        HmacPartial hmac
    );
}
