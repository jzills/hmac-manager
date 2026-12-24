using HmacManager.Operator.Entities;
using HmacManager.Operator.Rendering;
using k8s;
using NUnit.Framework;

namespace HmacManager.Operator.Tests;

/// <summary>
/// The API server may accept a number of any size where the CRD sets no maximum, which one installed
/// by an earlier chart does not. The policy has to be reported as invalid: failing to read it would
/// fail the list, and with it every other policy.
/// </summary>
[TestFixture]
public class OutOfRangeNumberTests
{
    [TestCase("\"clockSkewInSeconds\":3000000000", "clockSkewInSeconds")]
    [TestCase("\"clockSkewInSeconds\":-1", "clockSkewInSeconds")]
    [TestCase("\"nonce\":{\"maxAgeInSeconds\":3000000000}", "nonce.maxAgeInSeconds")]
    [TestCase("\"nonce\":{\"maxAgeInSeconds\":0}", "nonce.maxAgeInSeconds")]
    [TestCase("\"minimumSigningFormat\":3000000000", "minimumSigningFormat")]
    [TestCase("\"minimumSigningFormat\":1e300", "minimumSigningFormat")]
    [TestCase("\"clockSkewInSeconds\":-10000000000000000000", "clockSkewInSeconds")]
    [TestCase("\"nonce\":{\"maxAgeInSeconds\":10000000000000000000}", "nonce.maxAgeInSeconds")]
    public void A_number_out_of_range_is_read_and_reported(string field, string expected)
    {
        var policy = KubernetesJson.Deserialize<V1HmacPolicy>(
            $"{{\"metadata\":{{\"name\":\"huge\"}},\"spec\":{{\"publicKey\":\"{Guid.NewGuid()}\",{field}}}}}");

        var (isValid, message) = PolicyValidation.Validate(
            "huge", policy.Spec.PublicKey, "Zmlyc3Qta2V5", [],
            policy.Spec.ClockSkewInSeconds, policy.Spec.MinimumSigningFormat, policy.Spec.Nonce.MaxAgeInSeconds);

        Assert.That(isValid, Is.False);
        Assert.That(message, Does.StartWith(expected));
    }
}
