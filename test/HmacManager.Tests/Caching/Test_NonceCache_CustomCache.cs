using HmacManager.Caching;
using HmacManager.Components;
using HmacManager.Policies;

namespace Unit.Tests.Caching;

public class Test_NonceCache_CustomCache
{
    private class MaxAgeRecordingNonceCache : INonceCache
    {
        public readonly List<TimeSpan> MaxAges = new();

        public Task<bool> TryAddAsync(Guid nonce, DateTimeOffset dateRequested, TimeSpan maxAge)
        {
            MaxAges.Add(maxAge);
            return Task.FromResult(true);
        }
    }

    /// <summary>
    /// Implements the interface directly: <see cref="INonceCache.TryAddAsync"/>.
    /// </summary>
    private class TryAddOnlyNonceCache : INonceCache
    {
        private readonly HashSet<Guid> Nonces = new();

        public Task<bool> TryAddAsync(Guid nonce, DateTimeOffset dateRequested, TimeSpan maxAge) =>
            Task.FromResult(Nonces.Add(nonce));
    }

    [Test]
    public async Task Test_CustomCache_WithOnlyTryAddAsync_Works()
    {
        INonceCache cache = new TryAddOnlyNonceCache();
        var nonce = Guid.NewGuid();

        Assert.IsTrue(await cache.TryAddAsync(nonce, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30)));
        Assert.IsFalse(await cache.TryAddAsync(nonce, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30)));
    }

    [Test]
    public async Task Test_CustomCache_ReceivesPolicyMaxAge()
    {
        var cache = new MaxAgeRecordingNonceCache();
        var privateKey = "Hii9mvaSlUm9RRLwsfuUcg==";
        var options = new HmacManagerOptions("Policy")
        {
            MaxAgeInSeconds = 42,
            HeaderBuilder = new HmacHeaderBuilder(),
            HeaderParser = new HmacHeaderParser()
        };

        var hmacManager = new HmacManager.Components.HmacManager(
            options,
            new HmacFactory(new HmacSignatureProvider(new HmacSignatureProviderOptions
            {
                Algorithms = new Algorithms
                {
                    ContentHashAlgorithm = ContentHashAlgorithm.SHA256,
                    SigningHashAlgorithm = SigningHashAlgorithm.HMACSHA256
                },
                Keys = new KeyCredentials
                {
                    PublicKey = Guid.NewGuid(),
                    PrivateKey = privateKey
                },
                ContentHashGenerator = new ContentHashGenerator(ContentHashAlgorithm.SHA256),
                SignatureHashGenerator = new SignatureHashGenerator(privateKey, SigningHashAlgorithm.HMACSHA256)
            })),
            new HmacResultFactory(options.Policy, null),
            cache
        );

        var request = new HttpRequestMessage(HttpMethod.Get, "https://localhost/api/endpoint");
        await hmacManager.SignAsync(request);
        var result = await hmacManager.VerifyAsync(request);

        Assert.IsTrue(result.IsSuccess);
        Assert.That(cache.MaxAges, Is.EqualTo(new[] { TimeSpan.FromSeconds(42) }));
    }
}
