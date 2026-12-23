using HmacManager.Components;
using HmacManager.Exceptions;
using HmacManager.Mvc;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests.Components;

public class Test_HmacManager_SigningFormat
{
    private const string PublicKey = "37e3e675-370a-4ba9-af74-68f99b539f03";
    private const string PrivateKey = "zvg29s2cQ4idOqbUJWETOw==";
    private const string Url = "https://api.example.com/api/orders";

    private static HmacPolicyBuilder Configure(HmacPolicyBuilder policy) => policy
        .UsePublicKey(Guid.Parse(PublicKey))
        .UsePrivateKey(PrivateKey)
        .UseMemoryCache(30)
        .AddScheme("Scheme", scheme =>
        {
            scheme.AddHeader("X-Account");
            scheme.AddHeader("X-Role");
        });

    /// <summary>
    /// A manager for a process of its own, so signer and verifier share only configuration.
    /// </summary>
    private static IHmacManager Create(
        Action<HmacPolicyBuilder> configure, string? scheme = "Scheme", string policy = "Policy") =>
        new ServiceCollection()
            .AddLogging()
            .AddHmacManager(options => options.AddPolicy(policy, builder => configure(Configure(builder))))
            .BuildServiceProvider()
            .GetRequiredService<IHmacManagerFactory>()
            .Create(policy, scheme)!;

    private static IHmacManager Default(string? scheme = "Scheme", string policy = "Policy") =>
        Create(_ => { }, scheme, policy);

    private static HttpRequestMessage Request(string account = "acme:admin", string role = "user")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Add("X-Account", account);
        request.Headers.Add("X-Role", role);
        return request;
    }

    /// <summary>
    /// The same HMAC headers on a request whose scheme headers are the given ones.
    /// </summary>
    private static HttpRequestMessage Resend(HttpRequestMessage signed, string account, params string[] roles)
    {
        var request = new HttpRequestMessage(signed.Method, signed.RequestUri);
        foreach (var header in signed.Headers.Where(header => !header.Key.StartsWith("X-")))
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        request.Headers.TryAddWithoutValidation("X-Account", account);
        request.Headers.TryAddWithoutValidation("X-Role", roles);
        return request;
    }

    private static void SetSignature(HttpRequestMessage request, Func<string, string> change) =>
        request.Headers.Authorization = new(
            HmacAuthenticationDefaults.AuthenticationScheme, change(request.Headers.Authorization!.Parameter!));

    [Test]
    public async Task Test_Default_SignsInFormat2_AndVerifies()
    {
        var request = Request();
        await Default().SignAsync(request);

        var result = await Default().VerifyAsync(request);

        Assert.That(request.Headers.Authorization!.Parameter, Does.StartWith("2."));
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Hmac!.SigningFormat, Is.EqualTo(2));
    }

    [TestCase(1, true)]
    [TestCase(2, false)]
    public async Task Test_MovingTextBetweenHeaders_IsNoticedInFormat2(int signingFormat, bool isAccepted)
    {
        var request = Request("acme:admin", "user");
        await Create(policy => policy.UseSigningFormat(signingFormat)).SignAsync(request);

        var result = await Default().VerifyAsync(Resend(request, "acme", "admin:user"));

        Assert.That(result.IsSuccess, Is.EqualTo(isAccepted));
    }

    [TestCase(1, true)]
    [TestCase(2, false)]
    public async Task Test_AddingASecondValue_IsNoticedInFormat2(int signingFormat, bool isAccepted)
    {
        var request = Request("acme", "user");
        await Create(policy => policy.UseSigningFormat(signingFormat)).SignAsync(request);

        var result = await Default().VerifyAsync(Resend(request, "acme", "user", "admin"));

        Assert.That(result.IsSuccess, Is.EqualTo(isAccepted));
    }

    [Test]
    public async Task Test_AHeaderSentWithSeveralValues_Verifies()
    {
        var request = Request("acme", "user");
        request.Headers.Add("X-Role", "auditor");
        await Default().SignAsync(request);

        // HttpClient sends the values on one line, which is how a server receives them.
        var result = await Default().VerifyAsync(Resend(request, "acme", "user, auditor"));

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Hmac!.HeaderValues.Last().Value, Is.EqualTo("user, auditor"));
    }

    [Test]
    public async Task Test_AHeaderDotNetKnows_IsSignedAsItWasSent()
    {
        Action<HmacPolicyBuilder> configure = policy => policy.AddScheme("Accepts", scheme => scheme.AddHeader("Accept"));
        var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/json;q=0.9");

        var signed = await Create(configure, "Accepts").SignAsync(request);
        var result = await Create(configure, "Accepts").VerifyAsync(request);

        Assert.That(signed.Hmac!.SigningContent, Does.EndWith("\naccept:text/html,application/json;q=0.9"));
        Assert.That(result.IsSuccess, Is.True);
    }

    [TestCase(1, true)]
    [TestCase(2, false)]
    public async Task Test_APolicyWithAnotherName_IsNoticedInFormat2(int signingFormat, bool isAccepted)
    {
        var request = Request();
        await Create(policy => policy.UseSigningFormat(signingFormat), policy: "Other").SignAsync(request);

        Assert.That((await Default().VerifyAsync(request)).IsSuccess, Is.EqualTo(isAccepted));
    }

    [Test]
    public async Task Test_ChangingThePrefix_IsRefused()
    {
        var format2 = Request();
        await Default().SignAsync(format2);
        SetSignature(format2, signature => signature["2.".Length..]);

        var format1 = Request();
        await Create(policy => policy.UseSigningFormat(1)).SignAsync(format1);
        SetSignature(format1, signature => $"2.{signature}");

        Assert.That((await Default().VerifyAsync(format2)).IsSuccess, Is.False);
        Assert.That((await Default().VerifyAsync(format1)).IsSuccess, Is.False);
    }

    [TestCase(1, false)]
    [TestCase(2, true)]
    public async Task Test_MinimumSigningFormat_RefusesAnOlderFormat(int signingFormat, bool isAccepted)
    {
        var request = Request();
        await Create(policy => policy.UseSigningFormat(signingFormat)).SignAsync(request);

        var result = await Create(policy => policy.UseMinimumSigningFormat(2)).VerifyAsync(request);

        Assert.That(result.IsSuccess, Is.EqualTo(isAccepted));
    }

    [Test]
    public async Task Test_CustomSigningContent_IsNotAffected()
    {
        Action<HmacPolicyBuilder> configure = policy => policy
            .UseMinimumSigningFormat(2)
            .UseSigningContentBuilder(context => $"{context.Policy}|{context.Scheme}|{context.Nonce}");
        var request = Request();

        var signed = await Create(configure).SignAsync(request);
        var signature = request.Headers.Authorization!.Parameter!;
        var labeled = Resend(request, "acme:admin", "user");
        SetSignature(labeled, value => $"2.{value}");

        Assert.That(signed.Hmac!.SigningContent, Is.EqualTo($"Policy|Scheme|{signed.Hmac.Nonce}"));
        Assert.That(signature, Does.Not.StartWith("2."));
        Assert.That((await Create(configure).VerifyAsync(labeled)).IsSuccess, Is.False);
        Assert.That((await Create(configure).VerifyAsync(request)).IsSuccess, Is.True);
    }

    [Test]
    public void Test_ALineBreakInASignedValue_Throws() =>
        Assert.ThrowsAsync<BadHeaderFormatException>(() =>
            Default(scheme: null, policy: "Policy\nName").SignAsync(new HttpRequestMessage(HttpMethod.Get, Url)));

    [TestCase(0)]
    [TestCase(3)]
    public void Test_AnUnknownFormat_Throws(int signingFormat)
    {
        var builder = new HmacPolicyBuilder("Policy");
        var policy = Configure(new HmacPolicyBuilder("Policy")).Build();
        policy.MinimumSigningFormat = signingFormat;

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseSigningFormat(signingFormat));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseMinimumSigningFormat(signingFormat));
        Assert.That(() => new HmacPolicyCollection().Add(policy), Throws.Exception);
    }

    [TestCase(null, 2, null, 1)]
    [TestCase("1", 1, "2", 2)]
    public void Test_Configuration_BindsTheFormats(string? signing, int expectedSigning, string? minimum, int expectedMinimum)
    {
        var values = new Dictionary<string, string?>
        {
            ["Policies:0:Name"] = "Policy",
            ["Policies:0:Keys:PublicKey"] = PublicKey,
            ["Policies:0:Keys:PrivateKey"] = PrivateKey
        };
        if (signing is not null)
        {
            values["Policies:0:SigningFormat"] = signing;
            values["Policies:0:MinimumSigningFormat"] = minimum;
        }

        var policy = new ServiceCollection()
            .AddLogging()
            .AddHmacManager(new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection("Policies"))
            .BuildServiceProvider()
            .GetRequiredService<IHmacPolicyCollection>().Values.Single();

        Assert.That(policy.SigningFormat, Is.EqualTo(expectedSigning));
        Assert.That(policy.MinimumSigningFormat, Is.EqualTo(expectedMinimum));
    }
}
