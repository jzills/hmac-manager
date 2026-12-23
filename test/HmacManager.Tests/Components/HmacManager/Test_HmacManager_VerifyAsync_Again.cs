using HmacManager.Caching;
using HmacManager.Components;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using HmacManager.Schemes;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests.Components;

/// <summary>
/// A request checked against an old key and then the current one, as when a key is rotated. The
/// first check must leave the request as it found it.
/// </summary>
public class Test_HmacManager_VerifyAsync_Again
{
    private const string PrivateKey = "zvg29s2cQ4idOqbUJWETOw==";
    private const string OldPrivateKey = "Hii9mvaSlUm9RRLwsfuUcg==";

    private static IHmacManager Create(string privateKey, int signingFormat, string policy = "Policy", Action<HmacPolicyBuilder>? configure = null) =>
        new ServiceCollection()
            .AddLogging()
            .AddHmacManager(options => options.AddPolicy(policy, builder =>
            {
                builder.UsePublicKey(Guid.Parse("37e3e675-370a-4ba9-af74-68f99b539f03"));
                builder.UsePrivateKey(privateKey);
                builder.UseMemoryCache(30);
                builder.UseClockSkew(5);
                builder.UseSigningFormat(signingFormat);
                builder.AddScheme("Scheme", scheme => scheme.AddHeader("Accept"));
                configure?.Invoke(builder);
            }))
            .BuildServiceProvider()
            .GetRequiredService<IHmacManagerFactory>()
            .Create(policy, "Scheme")!;

    private static async Task<HttpRequestMessage> SignAsync(IHmacManager manager)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/api/orders");
        request.Headers.TryAddWithoutValidation("Accept", "text/html;q=0.8,a/b");
        Assert.That((await manager.SignAsync(request)).IsSuccess, Is.True);

        // As it arrives: the text of each header, none of it parsed.
        var received = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var header in request.Headers.NonValidated)
        {
            received.Headers.TryAddWithoutValidation(header.Key, header.Value.ToString());
        }

        return received;
    }

    [TestCase(1)]
    [TestCase(2)]
    public async Task A_Request_Refused_With_The_Old_Key_Verifies_With_The_Current_One(int signingFormat)
    {
        var request = await SignAsync(Create(PrivateKey, signingFormat));
        var received = request.Headers.NonValidated["Accept"].ToString();
        var current = Create(PrivateKey, signingFormat);

        Assert.That((await Create(OldPrivateKey, signingFormat).VerifyAsync(request)).IsSuccess, Is.False);
        Assert.That(request.Headers.NonValidated["Accept"].ToString(), Is.EqualTo(received));
        Assert.That((await current.VerifyAsync(request)).IsSuccess, Is.True);
        Assert.That((await current.VerifyAsync(request)).IsSuccess, Is.False, "a replay");
    }

    [Test]
    public async Task Custom_Signing_Content_That_Covers_The_Policy_Is_Only_Good_For_That_Policy()
    {
        static void UsePolicyName(HmacPolicyBuilder policy) =>
            policy.UseSigningContentBuilder(context => $"{context.Policy}|{context.Scheme}|{context.Nonce}|{context.DateRequested}");

        var request = await SignAsync(Create(PrivateKey, 2, "Read", UsePolicyName));

        Assert.That((await Create(PrivateKey, 2, "Admin", UsePolicyName).VerifyAsync(request)).IsSuccess, Is.False);
        Assert.That((await Create(PrivateKey, 2, "Read", UsePolicyName).VerifyAsync(request)).IsSuccess, Is.True);
    }

    [Test]
    public async Task A_Manager_Built_By_Hand_Verifies_Its_Own_Custom_Signing_Content()
    {
        var builder = new SchemeBuilder("Scheme");
        builder.AddHeader("X-A");
        var scheme = builder.Build();

        var provider = new HmacSignatureProvider(new HmacSignatureProviderOptions
        {
            Keys = new KeyCredentials { PublicKey = Guid.NewGuid(), PrivateKey = PrivateKey },
            Algorithms = new Algorithms(),
            ContentHashGenerator = new ContentHashGenerator(ContentHashAlgorithm.SHA256),
            SignatureHashGenerator = new SignatureHashGenerator(PrivateKey, SigningHashAlgorithm.HMACSHA256),
            SigningContentBuilder = new SigningContentBuilderAccessor(
                context => $"{context.Nonce}|{string.Join('|', context.HeaderValues.Select(header => header.Value))}")
        });

        var manager = new global::HmacManager.Components.HmacManager(
            new HmacManagerOptions("Policy")
            {
                Scheme = scheme,
                ClockSkewInSeconds = 5,
                MinimumSigningFormat = 2,
                HeaderBuilder = new HmacHeaderBuilder(),
                HeaderParser = new HmacHeaderParser()
            },
            new HmacFactory(provider),
            new HmacResultFactory("Policy", "Scheme"),
            new AcceptingNonceCache());

        var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/api/orders");
        request.Headers.Add("X-A", ["one", "two"]);
        await manager.SignAsync(request);

        Assert.That((await manager.VerifyAsync(request)).IsSuccess, Is.True);
    }

    private sealed class AcceptingNonceCache : INonceCache
    {
        public Task<bool> TryAddAsync(Guid nonce, DateTimeOffset dateRequested, TimeSpan maxAge) => Task.FromResult(true);
    }
}
