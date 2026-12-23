using HmacManager.Schemes;

namespace HmacManager.Components;

/// <summary>
/// Configuration options for <see cref="HmacManager"/>.
/// </summary>
public class HmacManagerOptions
{
    /// <summary>
    /// Gets the policy.
    /// </summary>
    public readonly string Policy;

    /// <summary>
    /// Initializes a new instance of the <see cref="HmacManagerOptions"/> class with the specified policy.
    /// </summary>
    /// <param name="policy">The policy to associate with <see cref="HmacManager"/>.</param>
    public HmacManagerOptions(string policy) => Policy = policy;

    /// <summary>
    /// Gets or sets the header scheme for authentication.
    /// </summary>
    public Scheme? Scheme { get; init; }

    /// <summary>
    /// Gets or sets the maximum allowable age of the signature in seconds.
    /// Default value is 30 seconds.
    /// </summary>
    public int MaxAgeInSeconds { get; init; } = 30;

    /// <summary>
    /// Gets or sets how far ahead of this host's clock a request may be dated, in seconds.
    /// Default value is 0, which rejects any request dated in the future.
    /// </summary>
    public int ClockSkewInSeconds { get; init; }

    /// <summary>
    /// The signing format requests are signed in: 2, or 1 for verifiers older than v3.0.0.
    /// </summary>
    public int SigningFormat { get; init; } = SigningFormats.Version2;

    /// <summary>
    /// The oldest signing format accepted when verifying. Set it to 2 once every signer uses format 2.
    /// </summary>
    public int MinimumSigningFormat { get; init; } = SigningFormats.Version1;

    /// <summary>
    /// Whether the policy builds its own signing content, which signing formats do not apply to.
    /// </summary>
    internal bool HasCustomSigningContent { get; init; }

    /// <summary>
    /// Gets or sets the <see cref="IHmacHeaderBuilder"/> used to build headers.
    /// </summary>
    public required IHmacHeaderBuilder HeaderBuilder { get; init; }

    /// <summary>
    /// Gets or sets the <see cref="IHmacHeaderParser"/> used to build headers.
    /// </summary>
    public required IHmacHeaderParser HeaderParser { get; init; }
}