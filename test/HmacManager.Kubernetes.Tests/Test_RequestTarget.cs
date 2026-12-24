using HmacManager.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HmacManager.Kubernetes.Tests;

/// <summary>
/// The application behind Envoy routes on the target as it was sent, so that is what a signature
/// has to cover, not the path this service's own server decoded it to.
/// </summary>
public class Test_RequestTarget
{
    private WebApplicationFactory<Program> _factory = null!;

    [SetUp]
    public void SetUp()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("HmacManager:0:Name", "MyPolicy");
            builder.UseSetting("HmacManager:0:Keys:PublicKey", "eb8e9dae-08bd-4883-80fe-1d9a103b30b5");
            builder.UseSetting("HmacManager:0:Keys:PrivateKey", "Hii9mvaSlUm9RRLwsfuUcg==");
            builder.UseSetting("HmacManager:0:Nonce:CacheType", "Memory");
            builder.UseSetting("HmacManager:0:Nonce:MaxAgeInSeconds", "30");
            builder.UseSetting("HmacManager:0:ClockSkewInSeconds", "5");
        });
    }

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [TestCase("/public", "/public", "/public")]
    [TestCase("/a%252Fb?x=%7E", "/a%252Fb?x=%7E", "/a%2Fb")]
    [TestCase("/a[1]|'", "/a[1]%7C'", "/a[1]|'")]
    public async Task Test_ARequest_IsAllowed_OnTheTargetItWasSignedFor(string signed, string sent, string decoded) =>
        Assert.That(await CheckAsync(signed, sent, decoded), Is.EqualTo(200));

    [TestCase("/admin/%252e%252e/public", "/admin/%2e%2e/public")]
    [TestCase("/admin/%2e%2e/public", "/public")]
    [TestCase("/admin/../public", "/public")]
    [TestCase("/admin\\public", "/admin\\public")]
    [TestCase("/public#/admin", "/public")]
    [TestCase("/admin", "/admin")]
    [TestCase("/public ", "/public ")]
    [TestCase("/public\t", "/public\t")]
    public async Task Test_ARequest_IsDenied_OnAnotherTarget(string sent, string decoded) =>
        Assert.That(await CheckAsync("/public", sent, decoded), Is.EqualTo(403));

    [TestCase("http://localhost/public#")]
    [TestCase("http://localhost/public?")]
    [TestCase("ftp")]
    [TestCase("")]
    public async Task Test_ARequest_IsDenied_WhenTheForwardedSchemeIsNotOne(string scheme) =>
        Assert.That(await CheckAsync("/public", "/admin", "/admin", scheme), Is.EqualTo(403));

    [TestCase("https")]
    [TestCase("HTTP")]
    public async Task Test_ARequest_IsAllowed_OnAForwardedScheme(string scheme) =>
        Assert.That(await CheckAsync("/public", "/public", "/public", scheme), Is.EqualTo(200));

    // One that is not a valid name, such as "xn--a", never gets here: ASP.NET Core closes the
    // connection while logging it, and the in-memory server would wait for a response forever.
    [TestCase("localhost/public")]
    public async Task Test_ARequest_IsDenied_WhenTheHostIsNotOne(string host) =>
        Assert.That(await CheckAsync("/public/public", "/public", "/public", host: host), Is.EqualTo(403));

    [TestCase("true", 403)]
    [TestCase("false", 200)]
    public async Task Test_ARequest_IsDenied_WhenEnvoyCutItsBodyShort(string partial, int expected) =>
        Assert.That(await CheckAsync("/public", "/public", "/public", partialBody: partial), Is.EqualTo(expected));

    private async Task<int> CheckAsync(
        string signed, string sent, string decoded, string? forwardedScheme = null, string host = "localhost", string? partialBody = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost{signed}");
        await _factory.Services.GetRequiredService<IHmacManagerFactory>().Create("MyPolicy")!.SignAsync(request);

        var context = await _factory.Server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Scheme = "http";
            context.Request.Headers.Host = host;
            context.Request.Path = decoded;
            context.Request.QueryString = new QueryString(sent.Contains('?') ? sent[sent.IndexOf('?')..] : string.Empty);
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = sent;

            foreach (var (name, values) in request.Headers)
            {
                context.Request.Headers[name] = values.ToArray();
            }

            if (partialBody is not null)
            {
                context.Request.Headers["x-envoy-auth-partial-body"] = partialBody;
            }

            if (forwardedScheme is not null)
            {
                context.Request.Headers["x-forwarded-proto"] = forwardedScheme;
            }
        });

        return context.Response.StatusCode;
    }
}
