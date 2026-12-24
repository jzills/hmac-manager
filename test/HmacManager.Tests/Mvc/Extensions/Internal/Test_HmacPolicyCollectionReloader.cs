using System.Text;
using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using HmacManager.Policies.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Unit.Tests.Mvc.Extensions.Internal;

[TestFixture]
public class Test_HmacPolicyCollectionReloader
{
    private const string GuidA = "00000000-0000-0000-0000-000000000001";
    private const string GuidB = "00000000-0000-0000-0000-000000000002";

    private string Path = null!;

    [SetUp]
    public void SetUp() => Path = System.IO.Path.GetTempFileName();

    [TearDown]
    public void TearDown() => File.Delete(Path);

    /// <summary>
    /// Registers HmacManager over a file-backed configuration section and returns the
    /// live policy collection together with the configuration root used to trigger reloads.
    /// This exercises the same public seam the Kubernetes host uses, so the tests are
    /// agnostic to how the reloader is wired internally.
    /// </summary>
    private (IHmacPolicyCollection Policies, IConfigurationRoot Root) Build(string json)
    {
        File.WriteAllText(Path, json);

        var root = new ConfigurationBuilder()
            .AddJsonFile(Path, optional: false, reloadOnChange: false)
            .Build();

        var services = new ServiceCollection();
        services.AddHmacManager(root.GetSection("HmacManager"));

        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IHmacPolicyCollection>(), root);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Reload_AppliesToPoliciesRegisteredWithAuthentication(bool hasEvents)
    {
        File.WriteAllText(Path, BuildJson(("PolicyA", GuidA, "key-a-v1")));
        var root = new ConfigurationBuilder().AddJsonFile(Path, optional: false, reloadOnChange: false).Build();

        var services = new ServiceCollection();
        var section = root.GetSection("HmacManager");
        _ = hasEvents
            ? services.AddAuthentication().AddHmac(section, new HmacManager.Mvc.HmacEvents())
            : services.AddAuthentication().AddHmac(section);

        var policies = services.BuildServiceProvider().GetRequiredService<IHmacPolicyCollection>();
        Assert.That(policies.TryGetValue("PolicyA", out _), Is.True);

        File.WriteAllText(Path, BuildJson(("PolicyB", GuidB, "key-b-v1")));
        root.Reload();

        Assert.That(policies.TryGetValue("PolicyA", out _), Is.False, "a revoked policy");
        Assert.That(policies.TryGetValue("PolicyB", out _), Is.True);
    }

    [Test]
    public void EveryRegistration_HasItsReloaderHosted()
    {
        File.WriteAllText(Path, BuildJson(("PolicyA", GuidA, "key-a-v1")));
        var section = new ConfigurationBuilder().AddJsonFile(Path, optional: false, reloadOnChange: false).Build()
            .GetSection("HmacManager");

        var services = new ServiceCollection().AddLogging();
        services.AddHmacManager(section);
        services.AddAuthentication().AddHmac(section);

        // The last policy set registered is the live one, so its failed reloads have to be logged.
        var hosted = services.BuildServiceProvider().GetServices<Microsoft.Extensions.Hosting.IHostedService>();
        Assert.That(hosted.OfType<HmacManager.Mvc.Extensions.Internal.HmacPolicyCollectionReloader>().Count(), Is.EqualTo(2));
    }

    [Test]
    public void Reload_AddsNewAndReplacesChangedAndRemovesMissingPolicies()
    {
        var (policies, root) = Build(BuildJson((("PolicyA", GuidA, "key-a-v1"))));

        Assert.IsTrue(policies.TryGetValue("PolicyA", out var policyA));
        Assert.AreEqual(Encode("key-a-v1"), policyA.Keys.PrivateKey);

        // Rotate PolicyA's key and introduce PolicyB.
        File.WriteAllText(Path, BuildJson(
            ("PolicyA", GuidA, "key-a-v2"),
            ("PolicyB", GuidB, "key-b-v1")));
        root.Reload();

        Assert.IsTrue(policies.TryGetValue("PolicyA", out var rotatedPolicyA));
        Assert.AreEqual(Encode("key-a-v2"), rotatedPolicyA.Keys.PrivateKey);
        Assert.IsTrue(policies.TryGetValue("PolicyB", out var policyB));
        Assert.AreEqual(Encode("key-b-v1"), policyB.Keys.PrivateKey);
        CollectionAssert.AreEquivalent(new[] { "PolicyA", "PolicyB" }, policies.Values.Select(p => p.Name));

        // Remove PolicyA entirely.
        File.WriteAllText(Path, BuildJson(("PolicyB", GuidB, "key-b-v1")));
        root.Reload();

        Assert.IsFalse(policies.TryGetValue("PolicyA", out _));
        CollectionAssert.AreEquivalent(new[] { "PolicyB" }, policies.Values.Select(p => p.Name));
    }

    [Test]
    public void Reload_WithMissingSection_LeavesPreviousPoliciesUnchanged()
    {
        var (policies, root) = Build(BuildJson(("PolicyA", GuidA, "key-a-v1")));

        // What a file that is briefly unreadable looks like, so not taken as every policy removed.
        File.WriteAllText(Path, "{}");
        Assert.DoesNotThrow(() => root.Reload());

        Assert.IsTrue(policies.TryGetValue("PolicyA", out var policyA));
        Assert.AreEqual(Encode("key-a-v1"), policyA.Keys.PrivateKey);
    }

#if NET10_0_OR_GREATER // Before .NET 10 the JSON provider reads an empty array as a missing section.
    [Test]
    public void Reload_WithEmptyArray_RemovesTheLastPolicy()
    {
        var (policies, root) = Build(BuildJson(("PolicyA", GuidA, "key-a-v1")));

        // What the operator writes once the last HmacPolicy is deleted.
        File.WriteAllText(Path, """{"HmacManager":[]}""");
        root.Reload();
        Assert.That(policies.Values, Is.Empty);

        File.WriteAllText(Path, BuildJson(("PolicyB", GuidB, "key-b-v1")));
        root.Reload();
        CollectionAssert.AreEquivalent(new[] { "PolicyB" }, policies.Values.Select(p => p.Name));
    }

    [Test]
    public void AddHmacManager_WithEmptyArray_StartsWithNoPolicies()
    {
        var (policies, _) = Build("""{"HmacManager":[]}""");

        Assert.That(policies.Values, Is.Empty);
    }
#endif

    [Test]
    public void AddHmacManager_WithMissingSection_Throws() =>
        Assert.Throws<System.Configuration.ConfigurationErrorsException>(() => Build("{}"));

    [Test]
    public void Reload_WithTransientInvalidPrivateKey_LeavesPreviousPoliciesUnchanged()
    {
        var (policies, root) = Build(BuildJson(("PolicyA", GuidA, "key-a-v1")));

        // Simulate a partially-synced rotation: config.json already lists PolicyA, but the
        // Secret volume hasn't caught up, so the private key is not (yet) valid base64.
        // Building the policy set throws a validation error that is NOT a ConfigurationErrorsException.
        File.WriteAllText(Path, BuildJsonRaw(("PolicyA", GuidA, "%%not-base64%%")));
        Assert.DoesNotThrow(() => root.Reload());

        Assert.IsTrue(policies.TryGetValue("PolicyA", out var policyA));
        Assert.AreEqual(Encode("key-a-v1"), policyA.Keys.PrivateKey);
    }

    [Test]
    public void Reload_UnderConcurrentReads_NeverThrowsAndKeepsPolicyVisible()
    {
        var (policies, root) = Build(BuildJson(("PolicyA", GuidA, "key-a-v1")));

        Exception? failure = null;
        var stop = false;

        var reader = Task.Run(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    if (!policies.TryGetValue("PolicyA", out _))
                    {
                        throw new InvalidOperationException("PolicyA was momentarily missing during a reload.");
                    }

                    // Materializes a snapshot of the backing store; races with an in-place mutation.
                    foreach (var _ in policies.Values) { }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        try
        {
            for (var i = 0; i < 3000 && failure is null; i++)
            {
                // Same policy name, alternating key value, so every reload is a replace.
                var version = i % 2 == 0 ? "key-a-v2" : "key-a-v1";
                File.WriteAllText(Path, BuildJson(("PolicyA", GuidA, version)));
                root.Reload();
            }
        }
        finally
        {
            Volatile.Write(ref stop, true);
            reader.Wait();
        }

        Assert.IsNull(failure, failure?.ToString());
    }

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string BuildJson(params (string Name, string PublicKey, string PrivateKey)[] policies) =>
        BuildJsonRaw(policies.Select(p => (p.Name, p.PublicKey, Encode(p.PrivateKey))).ToArray());

    private static string BuildJsonRaw(params (string Name, string PublicKey, string PrivateKey)[] policies)
    {
        var entries = policies.Select(policy => $$"""
            {
                "Name": "{{policy.Name}}",
                "Keys": {
                    "PublicKey": "{{policy.PublicKey}}",
                    "PrivateKey": "{{policy.PrivateKey}}"
                }
            }
            """);

        return $$"""{ "HmacManager": [{{string.Join(",", entries)}}] }""";
    }
}
