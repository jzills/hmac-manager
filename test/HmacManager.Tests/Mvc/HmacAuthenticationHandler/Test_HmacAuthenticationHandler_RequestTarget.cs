using System.Net.Sockets;
using System.Text;
using HmacManager.Components;
using HmacManager.Exceptions;
using HmacManager.Mvc;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Unit.Tests.Mvc;

/// <summary>
/// Requests over a real socket into Kestrel, which decodes the path the application routes on.
/// The request a signature is checked against has to name that same path.
/// </summary>
[TestFixture]
public class Test_HmacAuthenticationHandler_RequestTarget
{
    private WebApplication _app = null!;
    private int _port;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Services
            .AddAuthentication(HmacAuthenticationDefaults.AuthenticationScheme)
            .AddHmac(options => options.AddPolicy("Policy", Configure));

        _app = builder.Build();

        // Restores a prefix that a proxy stripped, as an application behind one does.
        _app.Use((context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Prefix", out var prefix))
            {
                context.Request.PathBase = prefix.ToString();
            }

            return next(context);
        });

        // Placed by hand: added automatically, it would run before the prefix is restored.
        _app.UseAuthentication();

        _app.Run(async context =>
        {
            var result = await context.AuthenticateAsync();
            context.Response.StatusCode = result.Succeeded ? 200 : 401;
        });

        await _app.StartAsync();
        _port = new Uri(_app.Urls.Single()).Port;
    }

    [OneTimeTearDown]
    public async Task StopAsync() => await _app.DisposeAsync();

    [TestCase("/admin/%252e%252e/public")]
    [TestCase("/admin/%252E./public")]
    [TestCase("/admin/x/%252e%252e/%252e%252e/public")]
    [TestCase("/admin/%255c%252e%252e/public")]
    [TestCase("/admin/public")]
    public async Task A_Request_Signed_For_One_Path_Is_Refused_On_Another(string target)
    {
        foreach (var signingFormat in new[] { 1, 2 })
        {
            var request = await SignAsync("/public", signingFormat);
            Assert.That(await SendAsync(target, request), Does.Contain(" 401 "), $"format {signingFormat}");
        }
    }

    [TestCase("/public")]
    [TestCase("/")]
    [TestCase("/a[1]")]
    [TestCase("/a%5B1%5D")]
    [TestCase("/a%2525")]
    [TestCase("/a%252Fb")]
    [TestCase("/a%2Fb")]
    [TestCase("/a%2fb")]
    [TestCase("/a%252e%252e/b")]
    [TestCase("/a/%252e%252e/b")]
    [TestCase("/caf%C3%A9/%FF")]
    [TestCase("/a|b/it's (x);v=1,2/c:d@e")]
    [TestCase("//a//b")]
    [TestCase("/a?x=%7Ejoe&y='b'&z={\"a\":1}|^`&ids[]=1&p=/../q")]
    [TestCase("/a?")]
    public async Task A_Request_Is_Verified_On_The_Path_It_Was_Signed_For(string target)
    {
        foreach (var signingFormat in new[] { 1, 2 })
        {
            var request = await SignAsync(target, signingFormat);
            Assert.That(await SendAsync(request.RequestUri!.PathAndQuery, request), Does.Contain(" 200 "), $"format {signingFormat}");
        }
    }

    [Test]
    public async Task A_Prefix_Restored_By_Middleware_Is_Part_Of_The_Verified_Path()
    {
        var request = await SignAsync("/prefix/a%20b/100%25");
        request.Headers.Add("X-Prefix", "/prefix");

        Assert.That(await SendAsync("/a%20b/100%25", request), Does.Contain(" 200 "));
    }

    [TestCase("/prefix/%FF", "/%FF")]
    [TestCase("/prefix/a%2541", "/a%2541")]
    public async Task A_Restored_Prefix_Leaves_The_Rest_Of_The_Path_As_It_Was_Sent(string signed, string sent)
    {
        var request = await SignAsync(signed);
        request.Headers.Add("X-Prefix", "/prefix");

        Assert.That(await SendAsync(sent, request), Does.Contain(" 200 "));
    }

    [Test]
    public async Task A_Literal_Percent_Does_Not_Hide_An_Escape_After_It()
    {
        foreach (var signingFormat in new[] { 1, 2 })
        {
            var request = await SignAsync("/items/100%25off", signingFormat);
            Assert.That(await SendAsync("/items/100%%6%66ff", request), Does.Contain(" 401 "), $"format {signingFormat}");
        }
    }

    [TestCase("xn--a")]
    [TestCase("xn--")]
    public async Task A_Host_That_Is_Not_A_Name_Is_Refused_Rather_Than_An_Error(string host)
    {
        var request = await SignAsync("/public");
        Assert.That(await SendAsync("/public", request, host), Does.Contain(" 401 "));
    }

    // Kestrel accepts these in the path of an HTTP/2 request.
    [TestCase(" ")]
    [TestCase("\t")]
    public void A_Target_With_Whitespace_Is_Refused(string whitespace)
    {
        foreach (var target in new[] { $"/public{whitespace}", $"/public?x=1{whitespace}", $"/{whitespace}" })
        {
            Assert.Throws<BadHeaderFormatException>(() => RequestTarget.CreateUri("https", "api.example.com", target), target);
        }
    }

    [Test]
    public async Task An_Empty_Host_Is_Refused_Rather_Than_An_Error()
    {
        var request = await SignAsync("/public");
        Assert.That(await SendAsync("/public", request, host: ""), Does.Contain(" 401 "));
    }

    private static void Configure(HmacPolicyBuilder policy)
    {
        policy.UsePublicKey(Guid.Parse("eb8e9dae-08bd-4883-80fe-1d9a103b30b5"));
        policy.UsePrivateKey("zvg29s2cQ4idOqbUJWETOw==");
        policy.UseMemoryCache(60);
        policy.UseClockSkew(5);
    }

    private async Task<HttpRequestMessage> SignAsync(string target, int signingFormat = 2)
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddHmacManager(options => options.AddPolicy("Policy", policy =>
            {
                Configure(policy);
                policy.UseSigningFormat(signingFormat);
            }))
            .BuildServiceProvider();

        var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_port}{target}");
        var result = await services.GetRequiredService<IHmacManagerFactory>().Create("Policy")!.SignAsync(request);
        Assert.That(result.IsSuccess, Is.True);
        return request;
    }

    private async Task<string> SendAsync(string target, HttpRequestMessage request, string? host = null)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", _port);

        var headers = string.Concat(request.Headers.Select(header => $"{header.Key}: {string.Join(", ", header.Value)}\r\n"));
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET {target} HTTP/1.1\r\nHost: {host ?? $"127.0.0.1:{_port}"}\r\nConnection: close\r\n{headers}\r\n"));

        using var reader = new StreamReader(stream);
        return await reader.ReadLineAsync() ?? string.Empty;
    }
}
