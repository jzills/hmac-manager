using HmacManager.Policies;

namespace HmacManager.Operator.Rendering;

/// <summary>
/// Validates a policy using the library's own rules rather than a re-implementation, by running
/// it through the public <see cref="HmacPolicyCollection.Add"/> path (the same validators the
/// pods enforce). This keeps "what is a valid policy" defined in exactly one place.
/// </summary>
/// <remarks>
/// Schemes, the clock skew and the signing format matter beyond their own policy: a verifier refuses
/// its whole configuration over a duplicate scheme name, a negative clock skew or an unknown format,
/// so a policy with any of them must never be published. It drops a scheme with no headers silently, which
/// would leave the policy looking usable when that scheme is not.
/// </remarks>
public static class PolicyValidation
{
    /// <returns>
    /// <c>IsValid</c> and, when invalid, a human-readable <c>Message</c> suitable for the
    /// resource's <c>.status</c>.
    /// </returns>
    public static (bool IsValid, string? Message) Validate(
        string name, string publicKey, string? privateKey, IReadOnlyList<ResolvedScheme> schemes,
        long clockSkewInSeconds = 0, long minimumSigningFormat = 1, long nonceMaxAgeInSeconds = 60)
    {
        if (string.IsNullOrWhiteSpace(privateKey))
        {
            return (false, "No private key available: privateKeySecretRef is unset or the referenced Secret/key was not found.");
        }

        if (!Guid.TryParse(publicKey, out var parsedPublicKey))
        {
            return (false, $"publicKey \"{publicKey}\" is not a valid GUID.");
        }

        // The resource holds them as 64-bit numbers, which is all the API server limits them to: a
        // narrower type there would fail to read the whole list of policies over one of them.
        if (nonceMaxAgeInSeconds is < 1 or > int.MaxValue)
        {
            return (false, $"nonce.maxAgeInSeconds must be between 1 and {int.MaxValue}.");
        }

        if (clockSkewInSeconds is < 0 or > int.MaxValue)
        {
            return (false, $"clockSkewInSeconds must be between 0 and {int.MaxValue}.");
        }

        if (minimumSigningFormat is < 1 or > 2)
        {
            return (false, "minimumSigningFormat must be 1 or 2.");
        }

        try
        {
            AddSchemes(name, schemes);

            new HmacPolicyCollection().Add(new HmacPolicy(name)
            {
                Keys = new KeyCredentials { PublicKey = parsedPublicKey, PrivateKey = privateKey },
                ClockSkewInSeconds = (int)clockSkewInSeconds,
                MinimumSigningFormat = (int)minimumSigningFormat,
            });

            return (true, null);
        }
        catch (Exception exception)
        {
            return (false, exception.Message);
        }
    }

    private static void AddSchemes(string name, IReadOnlyList<ResolvedScheme> schemes)
    {
        var builder = new HmacPolicyBuilder(name);
        foreach (var scheme in schemes)
        {
            if (scheme.Headers.Count == 0)
            {
                // The library's own message names neither the scheme nor the policy.
                throw new ArgumentException($"Scheme \"{scheme.Name}\" has no headers.");
            }

            builder.AddScheme(scheme.Name, configure =>
            {
                foreach (var header in scheme.Headers)
                {
                    configure.AddHeader(header.Name, header.ClaimType ?? header.Name);
                }
            });
        }
    }
}
