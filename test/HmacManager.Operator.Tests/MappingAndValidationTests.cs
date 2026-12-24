using System.Text;
using HmacManager.Components;
using HmacManager.Operator.Entities;
using HmacManager.Operator.Rendering;
using k8s.Models;
using NUnit.Framework;

namespace HmacManager.Operator.Tests;

[TestFixture]
public class MappingAndValidationTests
{
    private static string Key(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static V1HmacPolicy Policy(string name, Action<V1HmacPolicy.PolicySpec>? configure = null)
    {
        var spec = new V1HmacPolicy.PolicySpec
        {
            PublicKey = "00000000-0000-0000-0000-000000000001",
            Algorithms = new V1HmacPolicy.AlgorithmsSpec
            {
                ContentHash = ContentHashAlgorithm.SHA512,
                SigningHash = SigningHashAlgorithm.HMACSHA512,
            },
            Nonce = new V1HmacPolicy.NonceSpec { MaxAgeInSeconds = 45 },
            ClockSkewInSeconds = 5,
            MinimumSigningFormat = 2,
            Schemes =
            {
                new V1HmacPolicy.SchemeSpec
                {
                    Name = "UserContext",
                    Headers = { new V1HmacPolicy.HeaderSpec { Name = "X-UserId", ClaimType = "userId" } },
                },
            },
        };
        configure?.Invoke(spec);
        return new V1HmacPolicy { Metadata = new V1ObjectMeta { Name = name }, Spec = spec };
    }

    [Test]
    public void ToResolvedPolicy_maps_spec_fields_including_enum_names_and_schemes()
    {
        var resolved = PolicyMapper.ToResolvedPolicy(Policy("payments-api"), Key("secret"));

        Assert.AreEqual("payments-api", resolved.Name);
        Assert.AreEqual("00000000-0000-0000-0000-000000000001", resolved.PublicKey);
        Assert.AreEqual(Key("secret"), resolved.PrivateKey);
        Assert.AreEqual("SHA512", resolved.ContentHashAlgorithm);
        Assert.AreEqual("HMACSHA512", resolved.SigningHashAlgorithm);
        Assert.AreEqual(45, resolved.NonceMaxAgeInSeconds);
        Assert.AreEqual(5, resolved.ClockSkewInSeconds);
        Assert.AreEqual(2, resolved.MinimumSigningFormat);
        Assert.AreEqual(1, resolved.Schemes.Count);
        Assert.AreEqual("UserContext", resolved.Schemes[0].Name);
        Assert.AreEqual("X-UserId", resolved.Schemes[0].Headers[0].Name);
        Assert.AreEqual("userId", resolved.Schemes[0].Headers[0].ClaimType);
    }

    [Test]
    public void Validate_accepts_a_well_formed_policy()
    {
        var (isValid, message) = PolicyValidation.Validate("payments-api", "00000000-0000-0000-0000-000000000001", Key("secret"), []);

        Assert.IsTrue(isValid, message);
        Assert.IsNull(message);
    }

    [Test]
    public void Validate_rejects_a_missing_private_key()
    {
        var (isValid, message) = PolicyValidation.Validate("payments-api", "00000000-0000-0000-0000-000000000001", null, []);

        Assert.IsFalse(isValid);
        Assert.IsNotNull(message);
    }

    [Test]
    public void Validate_rejects_a_private_key_that_is_not_base64()
    {
        var (isValid, message) = PolicyValidation.Validate("payments-api", "00000000-0000-0000-0000-000000000001", "%%not-base64%%", []);

        Assert.IsFalse(isValid);
        Assert.IsNotNull(message);
    }

    [Test]
    public void Validate_rejects_a_public_key_that_is_not_a_guid()
    {
        var (isValid, message) = PolicyValidation.Validate("payments-api", "not-a-guid", Key("secret"), []);

        Assert.IsFalse(isValid);
        Assert.IsNotNull(message);
    }

    [Test]
    public void Validate_accepts_schemes_the_verifier_can_load()
    {
        var (isValid, message) = ValidateSchemes(
            new ResolvedScheme("First", [new ResolvedHeader("X-A", null)]),
            new ResolvedScheme("Second", [new ResolvedHeader("X-A", "claim")]));

        Assert.IsTrue(isValid, message);
    }

    [Test]
    public void Validate_rejects_a_scheme_without_headers()
    {
        var (isValid, message) = ValidateSchemes(new ResolvedScheme("Empty", []));

        Assert.IsFalse(isValid);
        Assert.That(message, Does.Contain("Empty"));
    }

    [Test]
    public void Validate_rejects_two_schemes_with_one_name()
    {
        // The verifier refuses every policy over this one, not just the policy that has it.
        var (isValid, message) = ValidateSchemes(
            new ResolvedScheme("Same", [new ResolvedHeader("X-A", null)]),
            new ResolvedScheme("Same", [new ResolvedHeader("X-B", null)]));

        Assert.IsFalse(isValid);
        Assert.That(message, Does.Contain("Same"));
    }

    [TestCase(0, true)]
    [TestCase(5, true)]
    [TestCase(-1, false)]
    public void Validate_rejects_a_negative_clock_skew(int clockSkewInSeconds, bool expected)
    {
        // The CRD does too, but a verifier refuses every policy over this one, so it is checked here as well.
        var (isValid, message) = PolicyValidation.Validate(
            "payments-api", "00000000-0000-0000-0000-000000000001", Key("secret"), [], clockSkewInSeconds);

        Assert.AreEqual(expected, isValid, message);
    }

    [TestCase(1, true)]
    [TestCase(2, true)]
    [TestCase(3, false)]
    public void Validate_rejects_an_unknown_signing_format(int minimumSigningFormat, bool expected)
    {
        var (isValid, message) = PolicyValidation.Validate(
            "payments-api", "00000000-0000-0000-0000-000000000001", Key("secret"), [],
            minimumSigningFormat: minimumSigningFormat);

        Assert.AreEqual(expected, isValid, message);
    }

    [Test]
    public void A_resource_without_a_signing_format_accepts_both() =>
        Assert.AreEqual(1, new V1HmacPolicy.PolicySpec().MinimumSigningFormat);

    private static (bool IsValid, string? Message) ValidateSchemes(params ResolvedScheme[] schemes) =>
        PolicyValidation.Validate("payments-api", "00000000-0000-0000-0000-000000000001", Key("secret"), schemes);
}
