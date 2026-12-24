using System.Security.Claims;
using HmacManager.Components;
using HmacManager.Mvc;
using HmacManager.Mvc.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Unit.Tests.Common;

namespace Unit.Tests.Mvc;

// The configuration overload takes its events as an argument, having no options delegate to set
// them in. They have to reach the options instance the handler reads, or a key that
// OnValidateKeysAsync rejects is accepted.
[TestFixture]
public class Test_HmacEvents_FromConfiguration : TestBase
{
    private static readonly Uri RequestUri = new("https://localhost:1122/api/endpoint");

    [Test]
    public async Task Test_OnValidateKeys_CanRejectTheRequest()
    {
        var keysSeen = Guid.Empty;
        var result = await AuthenticateAsync(new HmacEvents
        {
            OnValidateKeysAsync = (_, keys) =>
            {
                keysSeen = keys.PublicKey;
                return Task.FromResult(false);
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(keysSeen, Is.EqualTo(PublicKey));
            Assert.That(result.Succeeded, Is.False);
        });
    }

    [Test]
    public async Task Test_OnAuthenticationSuccess_AddsItsClaims()
    {
        var result = await AuthenticateAsync(new HmacEvents
        {
            OnAuthenticationSuccessAsync = (_, _) => Task.FromResult<Claim[]>([new Claim(ClaimTypes.Role, "admin")])
        });

        Assert.That(result.Principal?.IsInRole("admin"), Is.True);
    }

    [Test]
    public async Task Test_OnAuthenticationFailure_SuppliesTheException()
    {
        var failure = new InvalidOperationException("Custom");
        var result = await AuthenticateAsync(
            new HmacEvents { OnAuthenticationFailureAsync = (_, _) => Task.FromResult<Exception>(failure) },
            isTampered: true);

        Assert.That(result.Failure, Is.SameAs(failure));
    }

    private static async Task<AuthenticateResult> AuthenticateAsync(HmacEvents events, bool isTampered = false)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HmacManager:0:Name"] = "MyPolicy",
                ["HmacManager:0:Keys:PublicKey"] = PublicKey.ToString(),
                ["HmacManager:0:Keys:PrivateKey"] = PrivateKey
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication().AddHmac(configuration.GetSection("HmacManager"), events);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var request = new HttpRequestMessage(HttpMethod.Get, RequestUri);
        var signingResult = await scope.ServiceProvider
            .GetRequiredService<IHmacManagerFactory>()
            .Create("MyPolicy")!
            .SignAsync(request);
        Assert.That(signingResult.IsSuccess);

        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        httpContext.Request.ConfigureFor(
            isTampered ? new Uri(RequestUri, "/api/other") : RequestUri, HttpMethod.Get, new MemoryStream());
        foreach (var header in request.Headers)
        {
            httpContext.Request.Headers[header.Key] = header.Value.ToArray();
        }

        return await httpContext.AuthenticateAsync(HmacAuthenticationDefaults.AuthenticationScheme);
    }
}
