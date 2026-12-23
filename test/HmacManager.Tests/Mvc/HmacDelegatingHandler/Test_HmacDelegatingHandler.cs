using System.Net;
using System.Net.Http.Headers;
using HmacManager.Components;
using HmacManager.Exceptions;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using HmacManager.Schemes;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests.Mvc;

[TestFixture]
public class Test_HmacDelegatingHandler : TestBase
{
    private const string Url = "https://sample.com/api/orders";

    private ServiceProvider _provider = null!;

    [TearDown]
    public void TearDown() => _provider?.Dispose();

    [TestCase(false)]
    [TestCase(true)]
    public async Task Test_ARetryOutsideTheHandler_SendsAFreshSignatureThatVerifies(bool consolidateHeaders)
    {
        var manager = CreateManager(consolidateHeaders);
        var nonces = new List<Guid>();
        var server = new StubHandler(async request =>
        {
            var result = await manager.VerifyAsync(request);
            Assert.That(result.IsSuccess, Is.True, "The attempt did not verify.");
            nonces.Add(result.Hmac!.Nonce);
            return new HttpResponseMessage(nonces.Count == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        });

        using var client = new HttpClient(new RetryOnceHandler { InnerHandler = Sign(manager, server) });
        var response = await client.PostAsync(Url, new StringContent("{}"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(nonces, Has.Count.EqualTo(2).And.Unique);
    }

    [Test]
    public async Task Test_SigningWithoutASchemeAfterOneWithIt_LeavesNoSchemeBehind()
    {
        var withScheme = CreateManager(schemeName: "MyScheme");
        var withoutScheme = _provider.GetRequiredService<IHmacManagerFactory>().Create("MyPolicy")!;
        var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Add("X-Account", "1");

        await withScheme.SignAsync(request);
        await withoutScheme.SignAsync(request);

        Assert.That(request.Headers.Contains("Hmac-Scheme"), Is.False);
        Assert.That((await withoutScheme.VerifyAsync(request)).IsSuccess, Is.True);
    }

    [Test]
    public void Test_CredentialsOfAnotherScheme_AreNotDropped()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token");

        Assert.ThrowsAsync<FormatException>(() => CreateManager().SignAsync(request));
        Assert.That(request.Headers.Authorization!.Scheme, Is.EqualTo("Bearer"));
    }

    [Test]
    public void Test_ASigningFailure_ThrowsHmacSigningException_WithItsCause_AndIsCounted()
    {
        using var recorder = new MetricsRecorder();
        var sent = false;
        using var client = new HttpClient(Sign(CreateManager(schemeName: "MyScheme"), new StubHandler(_ =>
        {
            sent = true;
            return Task.FromResult(new HttpResponseMessage());
        })));

        // Without the scheme's X-Account header.
        var exception = Assert.ThrowsAsync<HmacSigningException>(() => client.GetAsync(Url));

        Assert.Multiple(() =>
        {
            Assert.That(exception!.InnerException, Is.InstanceOf<MissingHeaderException>());
            Assert.That(exception.Result.IsSuccess, Is.False);
            Assert.That(sent, Is.False, "The unsigned request was sent.");
            Assert.That(
                recorder.For("hmac_manager.signings").Select(signing => signing.Tags["hmac_manager.outcome"]),
                Is.EqualTo(new[] { "failed" }));
        });
    }

    [Test]
    public void Test_SynchronousSend_ThrowsWhatTheInnerHandlerThrew()
    {
        using var client = new HttpClient(Sign(
            CreateManager(), new StubHandler(_ => throw new HttpRequestException("unreachable"))));

        Assert.Throws<HttpRequestException>(() => client.Send(new HttpRequestMessage(HttpMethod.Get, Url)));
    }

    private IHmacManager CreateManager(bool consolidateHeaders = false, string? schemeName = null)
    {
        _provider = new ServiceCollection()
            .AddOptions()
            .AddHmacManager(options =>
            {
                if (consolidateHeaders)
                {
                    options.EnableConsolidatedHeaders();
                }

                options.AddPolicy("MyPolicy", policy =>
                {
                    policy.UsePublicKey(PublicKey);
                    policy.UsePrivateKey(PrivateKey);
                    policy.UseMemoryCache(30);
                    policy.AddScheme("MyScheme", scheme => scheme.AddHeader("X-Account"));
                });
            })
            .BuildServiceProvider();

        var factory = _provider.GetRequiredService<IHmacManagerFactory>();
        return (schemeName is null ? factory.Create("MyPolicy") : factory.Create("MyPolicy", schemeName))!;
    }

    private static HmacManager.Mvc.HmacDelegatingHandler Sign(IHmacManager manager, HttpMessageHandler inner) =>
        new(manager) { InnerHandler = inner };

    private sealed class RetryOnceHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode ? response : await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
