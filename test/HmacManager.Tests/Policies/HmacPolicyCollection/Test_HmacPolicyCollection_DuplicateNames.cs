using System.Text;
using HmacManager.Mvc;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using HmacManager.Schemes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests.Policies;

// A duplicate used to be skipped without a word, so adding a policy with a rotated key returned
// normally and left the old key in place.
[TestFixture]
public class Test_HmacPolicyCollection_DuplicateNames : TestBase
{
    [Test]
    public void Test_Add_ADuplicateName_ThrowsAndKeepsTheOriginal()
    {
        var policies = new HmacPolicyCollection();
        policies.Add(CreatePolicy(PrivateKey));

        var exception = Assert.Throws<ArgumentException>(() => policies.Add(CreatePolicy(PrivateKey2)));

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.Contain("MyPolicy").And.Not.Contain(PrivateKey2));
            Assert.That(policies.Get("MyPolicy")!.Keys.PrivateKey, Is.EqualTo(PrivateKey));
        });
    }

    [Test]
    public void Test_RemoveThenAdd_ReplacesThePolicy()
    {
        var policies = new HmacPolicyCollection();
        policies.Add(CreatePolicy(PrivateKey));

        policies.Remove("MyPolicy");
        policies.Add(CreatePolicy(PrivateKey2));

        Assert.That(policies.Get("MyPolicy")!.Keys.PrivateKey, Is.EqualTo(PrivateKey2));
    }

    [Test]
    public void Test_AddPolicy_ADuplicateName_FailsAtStartup() =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddHmacManager(options =>
        {
            options.AddPolicy("MyPolicy", Configure);
            options.AddPolicy("MyPolicy", Configure);
        }));

    [Test]
    public void Test_Configuration_ADuplicateName_FailsAtStartup()
    {
        var policy = $$"""{ "Name": "MyPolicy", "Keys": { "PublicKey": "{{PublicKey}}", "PrivateKey": "{{PrivateKey}}" } }""";
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes($$"""{ "HmacManager": [{{policy}}, {{policy}}] }""")))
            .Build();

        Assert.Throws<ArgumentException>(() =>
            new ServiceCollection().AddHmacManager(configuration.GetSection("HmacManager")));
    }

    [Test]
    public void Test_AddScheme_ADuplicateName_Throws()
    {
        var builder = new HmacPolicyBuilder();
        builder.AddScheme("Scheme", scheme => scheme.AddHeader("X-1"));

        Assert.Throws<ArgumentException>(() => builder.AddScheme("Scheme", scheme => scheme.AddHeader("X-2")));
    }

    private static void Configure(HmacPolicyBuilder policy)
    {
        policy.UsePublicKey(PublicKey);
        policy.UsePrivateKey(PrivateKey);
    }

    private static HmacPolicy CreatePolicy(string privateKey) =>
        new("MyPolicy") { Keys = new KeyCredentials { PublicKey = PublicKey, PrivateKey = privateKey } };
}
