using HmacManager.Components;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests;

public class Test_HmacPolicy_ClockSkew
{
    private const string PublicKey = "37e3e675-370a-4ba9-af74-68f99b539f03";
    private const string PrivateKey = "zvg29s2cQ4idOqbUJWETOw==";

    private static HmacPolicyBuilder Builder() =>
        new HmacPolicyBuilder("Policy").UsePublicKey(Guid.Parse(PublicKey)).UsePrivateKey(PrivateKey);

    private static IServiceProvider Configure(string? clockSkew)
    {
        var values = new Dictionary<string, string?>
        {
            ["Policies:0:Name"] = "Policy",
            ["Policies:0:Keys:PublicKey"] = PublicKey,
            ["Policies:0:Keys:PrivateKey"] = PrivateKey,
            ["Policies:0:Schemes:0:Name"] = "Scheme",
            ["Policies:0:Schemes:0:Headers:0:Name"] = "X-Account"
        };
        if (clockSkew is not null)
        {
            values["Policies:0:ClockSkewInSeconds"] = clockSkew;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new ServiceCollection()
            .AddLogging()
            .AddHmacManager(configuration.GetSection("Policies"))
            .BuildServiceProvider();
    }

    [Test]
    public void Test_Builder_DefaultsToZero() =>
        Assert.That(Builder().Build().ClockSkewInSeconds, Is.Zero);

    [Test]
    public void Test_Builder_SetsTheClockSkew() =>
        Assert.That(Builder().UseClockSkew(5).Build().ClockSkewInSeconds, Is.EqualTo(5));

    [Test]
    public void Test_Builder_WithANegativeValue_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Builder().UseClockSkew(-1));

    [Test]
    public void Test_Collection_WithANegativeValue_Throws()
    {
        var policy = Builder().Build();
        policy.ClockSkewInSeconds = -1;

        Assert.That(() => new HmacPolicyCollection().Add(policy), Throws.Exception);
    }

    [TestCase(null, 0)]
    [TestCase("5", 5)]
    public void Test_Configuration_BindsTheClockSkew(string? configured, int expected) =>
        Assert.That(
            Configure(configured).GetRequiredService<IHmacPolicyCollection>().Values.Single().ClockSkewInSeconds,
            Is.EqualTo(expected));

    [Test]
    public void Test_Configuration_WithANegativeValue_Throws() =>
        Assert.That(() => Configure("-1").GetRequiredService<IHmacPolicyCollection>(), Throws.Exception);

    [TestCase(null)]
    [TestCase("Scheme")]
    public void Test_Factory_PassesTheClockSkewToTheManager(string? scheme)
    {
        var manager = Configure("5").GetRequiredService<IHmacManagerFactory>().Create("Policy", scheme);

        Assert.That(((HmacManager.Components.HmacManager)manager!).Options.ClockSkewInSeconds, Is.EqualTo(5));
    }
}
