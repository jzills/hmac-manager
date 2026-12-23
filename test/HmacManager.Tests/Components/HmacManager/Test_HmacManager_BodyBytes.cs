using System.Security.Cryptography;
using System.Text;
using HmacManager.Components;
using HmacManager.Mvc.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Unit.Tests.Components;

[TestFixture]
public class Test_HmacManager_BodyBytes
{
    private static IHmacManager Create() =>
        new ServiceCollection().AddLogging().AddHmacManager(options => options.AddPolicy("Policy", policy =>
        {
            policy.UsePublicKey(Guid.Parse("eb8e9dae-08bd-4883-80fe-1d9a103b30b5"));
            policy.UsePrivateKey("zvg29s2cQ4idOqbUJWETOw==");
            policy.UseMemoryCache(30);
        })).BuildServiceProvider().GetRequiredService<IHmacManagerFactory>().Create("Policy")!;

    private static HttpRequestMessage Request(byte[] body, string? contentType = null)
    {
        var content = new ByteArrayContent(body);
        if (contentType is not null)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        return new HttpRequestMessage(HttpMethod.Post, "https://localhost/api") { Content = content };
    }

    [Test]
    public async Task Test_ABinaryBody_Verifies()
    {
        var manager = Create();
        var request = Request([0x89, 0xFF, 0x00, 0x80]);

        Assert.That((await manager.SignAsync(request)).IsSuccess, Is.True);
        Assert.That((await manager.VerifyAsync(request)).IsSuccess, Is.True);
    }

    [Test]
    public async Task Test_AnAlteredBinaryBody_IsRejected()
    {
        // Both bytes are invalid UTF-8, so both decode to the same replacement character.
        var manager = Create();
        var request = Request([1, 0xFF, 2]);
        await manager.SignAsync(request);

        request.Content = new ByteArrayContent([1, 0xFE, 2]);

        Assert.That((await manager.VerifyAsync(request)).IsSuccess, Is.False);
    }

    [TestCase("text/plain; charset=bogus")]
    [TestCase("text/plain; charset=utf-16")]
    [TestCase("text/plain; charset=iso-8859-1")]
    public async Task Test_TheCharset_DoesNotChangeTheHash(string contentType)
    {
        var body = "Café"u8.ToArray();

        var result = await Create().SignAsync(Request(body, contentType));

        Assert.That(result.Hmac!.SigningContent, Does.EndWith($"\n{Convert.ToBase64String(SHA256.HashData(body))}"));
    }

    [TestCase(ContentHashAlgorithm.SHA1)]
    [TestCase(ContentHashAlgorithm.SHA256)]
    [TestCase(ContentHashAlgorithm.SHA512)]
    public async Task Test_Text_HashesAsItDidBefore(ContentHashAlgorithm algorithm)
    {
        const string text = "{\"name\":\"Zoë\"}";
        var generator = new ContentHashGenerator(algorithm);

        Assert.That(generator.Hash(Encoding.UTF8.GetBytes(text)), Is.EqualTo(await generator.HashAsync(text)));
    }
}
