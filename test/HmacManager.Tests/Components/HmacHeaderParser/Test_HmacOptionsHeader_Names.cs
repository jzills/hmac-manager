using System.Text;
using HmacManager.Components;
using HmacManager.Exceptions;
using HmacManager.Extensions;
using HmacManager.Mvc;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests.Components;

[TestFixture]
public class Test_HmacOptionsHeader_Names
{
    // The same pairs are in client/lib/test/hmac-options-header-names.test.ts, which is what
    // keeps the two implementations able to read each other's header.
    [TestCase("Plain", "SG1hYy1Qb2xpY3k9UGxhaW4=")]
    [TestCase("R&D", "SG1hYy1Qb2xpY3k9UiUyNkQ=")]
    [TestCase("50%", "SG1hYy1Qb2xpY3k9NTAlMjU=")]
    [TestCase("a%26b", "SG1hYy1Qb2xpY3k9YSUyNTI2Yg==")]
    [TestCase("a%2526b", "SG1hYy1Qb2xpY3k9YSUyNTI1MjZi")]
    [TestCase("Café", "SG1hYy1Qb2xpY3k9Q2Fmw6k=")]
    [TestCase("日本 & co", "SG1hYy1Qb2xpY3k95pel5pysICUyNiBjbw==")]
    public void Test_Escape_MatchesTheTypeScriptClient(string name, string expected)
    {
        var field = $"Hmac-Policy={HmacOptionsEncoding.Escape(name)}";

        Assert.That(Convert.ToBase64String(Encoding.UTF8.GetBytes(field)), Is.EqualTo(expected));
        Assert.That(HmacOptionsEncoding.Unescape(field["Hmac-Policy=".Length..]), Is.EqualTo(name));
    }

    [TestCase("50%")]
    [TestCase("100% & more")]
    public void Test_Unescape_LeavesAPercentSignFromAnEarlierVersionAlone(string name) =>
        Assert.That(HmacOptionsEncoding.Unescape(name), Is.EqualTo(name));

    [TestCase("Plain")]
    [TestCase("R&D")]
    [TestCase("50%")]
    [TestCase("a%26b")]
    [TestCase("a%2526b")]
    [TestCase("Café")]
    [TestCase("日本 & co")]
    public async Task Test_ConsolidatedHeaders_VerifyForAnyPolicyAndSchemeName(string name)
    {
        using var provider = new ServiceCollection().AddLogging().AddHmacManager(options =>
        {
            options.EnableConsolidatedHeaders();
            options.AddPolicy(name, policy =>
            {
                policy.UsePublicKey(Guid.Parse("eb8e9dae-08bd-4883-80fe-1d9a103b30b5"));
                policy.UsePrivateKey("zvg29s2cQ4idOqbUJWETOw==");
                policy.UseMemoryCache(30);
                policy.AddScheme(name, scheme => scheme.AddHeader("X-Account"));
            });
        }).BuildServiceProvider();

        var factory = provider.GetRequiredService<IHmacManagerFactory>();
        var request = new HttpRequestMessage(HttpMethod.Get, "https://localhost/api");
        request.Headers.Add("X-Account", "1");
        Assert.That((await factory.Create(name, name)!.SignAsync(request)).IsSuccess, Is.True);

        var parsed = new HmacOptionsHeaderParser().CreateParser(request.Headers).Parse(out _);
        Assert.Multiple(() =>
        {
            Assert.That(parsed.Policy, Is.EqualTo(name));
            Assert.That(parsed.Scheme, Is.EqualTo(name));
        });
        Assert.That((await factory.Create(name, name)!.VerifyAsync(request)).IsSuccess, Is.True);
    }
}
