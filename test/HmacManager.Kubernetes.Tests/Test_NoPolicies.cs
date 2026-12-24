using HmacManager.Components;
using HmacManager.Mvc;
using HmacManager.Policies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HmacManager.Kubernetes.Tests;

/// <summary>
/// The operator writes the policies the service mounts, and may do so after the pod starts. A pod
/// with none has to run and refuse everything, then pick the policies up when they arrive.
/// </summary>
public class Test_NoPolicies
{
    private WebApplicationFactory<Program> _factory = null!;

    [SetUp]
    public void SetUp() => _factory = new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Test_WithNoPolicies_StartsAndRefusesEveryRequest()
    {
        using var client = _factory.CreateClient();

        var unsigned = await client.GetAsync("/api/orders");

        using var signed = new HttpRequestMessage(HttpMethod.Get, "/api/orders");
        signed.Headers.TryAddWithoutValidation("Authorization", "Hmac c2lnbmF0dXJl");
        signed.Headers.Add("Hmac-Policy", "MyPolicy");
        signed.Headers.Add("Hmac-Nonce", Guid.NewGuid().ToString());
        signed.Headers.Add("Hmac-DateRequested", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString());
        var unknownPolicy = await client.SendAsync(signed);

        Assert.Multiple(() =>
        {
            Assert.That((int)unsigned.StatusCode, Is.EqualTo(403));
            Assert.That((int)unknownPolicy.StatusCode, Is.EqualTo(403));
        });
    }

    [Test]
    public void Test_InDevelopment_ThereAreNoPoliciesEither()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Development"));

        Assert.That(factory.Services.GetRequiredService<IHmacPolicyCollection>().Values, Is.Empty);
    }

    [Test]
    public async Task Test_APolicyThatArrivesLater_IsServed()
    {
        var configuration = (IConfigurationRoot)_factory.Services.GetRequiredService<IConfiguration>();
        configuration["HmacManager:0:Name"] = "MyPolicy";
        configuration["HmacManager:0:Keys:PublicKey"] = "eb8e9dae-08bd-4883-80fe-1d9a103b30b5";
        configuration["HmacManager:0:Keys:PrivateKey"] = "Hii9mvaSlUm9RRLwsfuUcg==";
        configuration.Reload();

        var hmacManager = _factory.Services.GetRequiredService<IHmacManagerFactory>().Create("MyPolicy");
        Assert.That(hmacManager, Is.Not.Null);

        using var client = _factory.CreateDefaultClient(new HmacDelegatingHandler(hmacManager!));
        Assert.That((int)(await client.GetAsync("/api/orders")).StatusCode, Is.EqualTo(200));
    }
}
