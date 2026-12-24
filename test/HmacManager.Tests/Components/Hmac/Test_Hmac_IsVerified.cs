namespace Unit.Tests.Components;

[TestFixture]
public class Test_Hmac_IsVerified
{
    [TestCase("c2lnbmF0dXJl", "c2lnbmF0dXJl", true)]
    [TestCase("c2lnbmF0dXJl", "C2lnbmF0dXJl", false)]
    [TestCase("c2lnbmF0dXJl", "c2lnbmF0dXJm", false)]
    [TestCase("c2lnbmF0dXJl", "c2lnbmF0dXJ", false)]
    [TestCase("c2lnbmF0dXJl", "", false)]
    [TestCase("c2lnbmF0dXJl", null, false)]
    [TestCase(null, null, false, Description = "Nothing was computed, so nothing was verified.")]
    public void Test(string? expected, string? presented, bool isVerified)
    {
        var hmac = new HmacManager.Components.Hmac { Policy = "MyPolicy", Signature = expected };
        var other = new HmacManager.Components.Hmac { Policy = "MyPolicy", Signature = presented };

        Assert.That(hmac.IsVerified(other), Is.EqualTo(isVerified));
    }

    // Built here because an attribute argument is itself stored as UTF-8, which would make them equal.
    [Test]
    public void Test_DifferentStringsWithTheSameUtf8Bytes() =>
        Test(new string((char)0xD800, 1), new string((char)0xD801, 1), isVerified: false);

    [Test]
    public void Test_WithoutAnotherHmac() => Assert.That(
        new HmacManager.Components.Hmac { Policy = "MyPolicy", Signature = "c2lnbmF0dXJl" }.IsVerified(null), Is.False);
}
