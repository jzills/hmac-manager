using Microsoft.Extensions.Caching.Memory;
using HmacManager.Components;
using HmacManager.Mvc.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests;

// Nonces used to be kept in the application's IMemoryCache, so its settings and its other users
// decided whether a nonce was remembered.
[TestFixture]
public class Test_Memory_ReplayAttack_SharedMemoryCache : TestBase
{
    [Test]
    public async Task Test_ASizeLimitOnTheApplicationsCache_DoesNotAffectVerification()
    {
        await using var provider = CreateProvider(options => options.SizeLimit = 1);
        var request = await SignAsync(provider);

        Assert.That(await VerifyAsync(provider, request), Is.True);
        Assert.That(await VerifyAsync(provider, request), Is.False, "The replay was accepted.");
    }

    [Test]
    public async Task Test_CompactingTheApplicationsCache_DoesNotAllowAReplay()
    {
        await using var provider = CreateProvider(_ => { });
        var request = await SignAsync(provider);
        Assert.That(await VerifyAsync(provider, request), Is.True);

        ((MemoryCache)provider.GetRequiredService<IMemoryCache>()).Compact(1.0);

        Assert.That(await VerifyAsync(provider, request), Is.False, "The replay was accepted.");
    }

    private static ServiceProvider CreateProvider(Action<MemoryCacheOptions> configureCache) =>
        new ServiceCollection()
            .AddMemoryCache(configureCache)
            .AddHmacManager(options => options.AddPolicy("MyPolicy", policy =>
            {
                policy.UsePublicKey(PublicKey);
                policy.UsePrivateKey(PrivateKey);
                policy.UseMemoryCache(30);
            }))
            .BuildServiceProvider();

    private static async Task<HttpRequestMessage> SignAsync(IServiceProvider provider)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://sample.com/api/orders");
        using var scope = provider.CreateScope();
        await CreateManager(scope).SignAsync(request);
        return request;
    }

    // A scope each, as each request has: the store has to outlive it.
    private static async Task<bool> VerifyAsync(IServiceProvider provider, HttpRequestMessage request)
    {
        using var scope = provider.CreateScope();
        return (await CreateManager(scope).VerifyAsync(request)).IsSuccess;
    }

    private static IHmacManager CreateManager(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IHmacManagerFactory>().Create("MyPolicy")!;
}
