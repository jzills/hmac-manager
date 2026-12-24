using System.Text.Json;
using HmacManager.Policies;
using HmacManager.Schemes;

namespace Unit.Tests;

// A header lost here is neither required nor signed, and nothing reports it.
public class Test_HmacPolicy_JsonConverter_Schemes : TestBase
{
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(5)]
    public void Test_Read_KeepsEveryHeader(int count)
    {
        var headers = Enumerable.Range(1, count).Select(i => (Name: $"X-{i}", ClaimType: $"Claim-{i}")).ToArray();
        var policy = Read(new[]
        {
            new { Name = "Scheme", Headers = headers.Select(h => new { h.Name, h.ClaimType }) }
        });

        Assert.That(HeadersOf(policy, "Scheme"), Is.EqualTo(headers));
    }

    [Test]
    public void Test_Read_KeepsEveryScheme()
    {
        var policy = Read(new[]
        {
            new { Name = "A", Headers = new[] { new { Name = "X-1" }, new { Name = "X-2" } } },
            new { Name = "B", Headers = new[] { new { Name = "X-3" }, new { Name = "X-4" } } }
        });

        Assert.Multiple(() =>
        {
            Assert.That(HeadersOf(policy, "A").Select(h => h.Name), Is.EqualTo(new[] { "X-1", "X-2" }));
            Assert.That(HeadersOf(policy, "B").Select(h => h.Name), Is.EqualTo(new[] { "X-3", "X-4" }));
        });
    }

    [Test]
    public void Test_Read_WithHeadersBeforeTheName()
    {
        var policy = Read(new[] { new { Headers = new[] { new { Name = "X-1" }, new { Name = "X-2" } }, Name = "Scheme" } });

        Assert.That(HeadersOf(policy, "Scheme").Select(h => h.Name), Is.EqualTo(new[] { "X-1", "X-2" }));
    }

    [Test]
    public void Test_Write_ThenRead_KeepsEveryHeader()
    {
        var builder = new SchemeBuilder("Scheme");
        builder.AddHeader("X-1", "Claim-1");
        builder.AddHeader("X-2", "Claim-2");
        var schemes = new SchemeCollection();
        schemes.Add(builder.Build());

        var options = new JsonSerializerOptions { Converters = { new SchemeCollectionJsonConverter() } };
        var read = JsonSerializer.Deserialize<SchemeCollection>(JsonSerializer.Serialize(schemes, options), options)!;

        Assert.That(read.Get("Scheme")!.Headers.GetAll(), Is.EqualTo(schemes.Get("Scheme")!.Headers.GetAll()));
    }

    private static HmacPolicy Read(object schemes) => JsonSerializer.Deserialize<HmacPolicy>(
        JsonSerializer.Serialize(new { Name = "Policy", Keys = new { PublicKey, PrivateKey }, Schemes = schemes }))!;

    private static (string? Name, string? ClaimType)[] HeadersOf(HmacPolicy policy, string scheme) =>
        policy.Schemes.Get(scheme)!.Headers.GetAll().Select(h => (h.Name, h.ClaimType)).ToArray();
}
