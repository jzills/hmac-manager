using System.Security.Cryptography;
using HmacManager.Exceptions;

namespace HmacManager.Components;

/// <summary>
/// A class representing a <see cref="ContentHashGenerator"/>.
/// </summary>
public sealed class ContentHashGenerator : HashGeneratorBase, IHashGenerator
{
    /// <summary>
    /// Specifies the algorithm used for computing content hashes.
    /// </summary>
    private readonly ContentHashAlgorithm _contentHashAlgorithm;

    /// <summary>
    /// Creates a <see cref="ContentHashGenerator"/> object.
    /// </summary>
    /// <param name="contentHashAlgorithm"><see cref="ContentHashAlgorithm"/></param>
    /// <returns>A <see cref="ContentHashGenerator"/> object.</returns>
    public ContentHashGenerator(ContentHashAlgorithm contentHashAlgorithm) => _contentHashAlgorithm = contentHashAlgorithm;

    /// <inheritdoc/>
    public Task<string> HashAsync(string content)
    {
        using HashAlgorithm hashAlgorithm = _contentHashAlgorithm switch
        {
            ContentHashAlgorithm.SHA1   => SHA1  .Create(),
            ContentHashAlgorithm.SHA256 => SHA256.Create(),
            ContentHashAlgorithm.SHA512 => SHA512.Create(),
            _                           => throw new HashAlgorithmNotSupportedException(_contentHashAlgorithm)
        };

        return ExecuteAsync(hashAlgorithm, content);
    }

    /// <summary>
    /// Computes a hash of the specified bytes, exactly as they are sent.
    /// </summary>
    /// <param name="content">The bytes to hash.</param>
    /// <returns>The hash, encoded as base64.</returns>
    /// <exception cref="HashAlgorithmNotSupportedException">Thrown if the algorithm is not supported.</exception>
    public string Hash(ReadOnlySpan<byte> content) => Convert.ToBase64String(_contentHashAlgorithm switch
    {
        ContentHashAlgorithm.SHA1   => SHA1  .HashData(content),
        ContentHashAlgorithm.SHA256 => SHA256.HashData(content),
        ContentHashAlgorithm.SHA512 => SHA512.HashData(content),
        _                           => throw new HashAlgorithmNotSupportedException(_contentHashAlgorithm)
    });
}
