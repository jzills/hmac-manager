using HmacManager.Extensions;
using HmacManager.Headers;
using HmacManager.Mvc.Extensions.Internal;

namespace HmacManager.Components;

/// <summary>
/// Provides functionality to compute HMAC signatures and signing content for HTTP requests.
/// </summary>
public class HmacSignatureProvider : IHmacSignatureProvider
{
    /// <summary>
    /// Options used to configure the HMAC signature provider.
    /// </summary>
    protected readonly HmacSignatureProviderOptions Options;

    /// <summary>
    /// Initializes a new instance of the <see cref="HmacSignatureProvider"/> class with the specified options.
    /// </summary>
    /// <param name="options">The options for configuring the HMAC signature provider.</param>
    public HmacSignatureProvider(HmacSignatureProviderOptions options) => Options = options;

    /// <summary>
    /// Whether the signing content comes from an application's own builder.
    /// </summary>
    internal bool HasCustomSigningContent => Options.SigningContentBuilder.IsCustom;

    /// <summary>
    /// Computes the HMAC signature for the provided signing content.
    /// </summary>
    /// <param name="signingContent">The content to sign.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains the computed HMAC signature as a string.</returns>
    /// <exception cref="ArgumentException">Thrown if <paramref name="signingContent"/> is null or whitespace.</exception>
    public async Task<string> ComputeSignatureAsync(string signingContent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signingContent);
        
        return SigningFormats.Label(
            await Options.SignatureHashGenerator.HashAsync(signingContent), signingContent);
    }

    /// <summary>
    /// Computes the signing content for an HTTP request, including headers and content hash if applicable.
    /// </summary>
    /// <param name="request">The HTTP request message.</param>
    /// <param name="hmac">The date, nonce, names, header values and signing format to compute it from.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains the computed signing content as a string.</returns>
    public async Task<string> ComputeSigningContentAsync(
        HttpRequestMessage request,
        HmacPartial hmac
    )
    {
        var builderFactory =
            hmac.SigningFormat == SigningFormats.Version2 && !Options.SigningContentBuilder.IsCustom
                ? new SigningContentBuilderVersion2()
                : Options.SigningContentBuilder;

        var builder = builderFactory.CreateBuilder()
            .WithRequest(request)
            .WithPublicKey(Options.Keys.PublicKey)
            .WithDateRequested(hmac.DateRequested)
            .WithNonce(hmac.Nonce)
            .WithNames(hmac.Policy, hmac.Scheme)
            .WithHeaderValues(hmac.HeaderValues);

        // A body of unknown length (a non-seekable stream) would count as content even when
        // empty, while the verifier measures the zero bytes it receives and hashes nothing.
        // Buffer it first so HasContent sees the real length; reading it below buffers anyway.
        if (request.Content is not null && request.Content.Headers.ContentLength is null)
        {
            await request.Content.LoadIntoBufferAsync();
        }

        if (request.HasContent())
        {
            // The bytes and not the text: decoding turns every invalid sequence into the same
            // character, so different bodies would hash the same.
            var contentBytes = await request.Content!.ReadAsByteArrayAsync();
            var contentHash = Options.ContentHashGenerator.Hash(contentBytes);
            builder.WithContentHash(contentHash);
        }

        return builder.Build();
    }
}