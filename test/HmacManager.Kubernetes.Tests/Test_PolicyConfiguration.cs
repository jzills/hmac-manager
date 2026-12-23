using HmacManager.Mvc.Extensions;
using HmacManager.Policies;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HmacManager.Kubernetes.Tests;

/// <summary>
/// The mounted files as a pod sees them: <c>config.json</c> from the ConfigMap, and the key files and
/// <c>policies.json</c> from the Secret. The two volumes can be a step apart.
/// </summary>
public class Test_PolicyConfiguration
{
    private string _directory = null!;
    private IConfigurationRoot _configuration = null!;
    private ServiceProvider _provider = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Directory.CreateTempSubdirectory("hmac-policies-").FullName;
        Directory.CreateDirectory(Path.Combine(_directory, "secrets"));
    }

    [TearDown]
    public void TearDown()
    {
        _provider?.Dispose();
        (_configuration as IDisposable)?.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void Test_PoliciesJson_IsUsedAlone_WhenTheConfigMapIsAStepBehind()
    {
        WriteConfigMap("a", "b");
        WritePoliciesJson("b", "c");

        Assert.That(Start(), Is.EqualTo(new[] { "b:key-b", "c:key-c" }));
    }

    [Test]
    public void Test_PoliciesJson_WithFewerPolicies_DoesNotInheritTheRest()
    {
        WriteConfigMap("a", "b");
        WriteKeyFiles("a", "b");
        WritePoliciesJson("b");

        Assert.That(Start(), Is.EqualTo(new[] { "b:key-b" }));
    }

    [Test]
    public void Test_WithoutPoliciesJson_TheSeparateFilesAreRead()
    {
        WriteConfigMap("a", "b");
        WriteKeyFiles("a", "b");

        Assert.That(Start(), Is.EqualTo(new[] { "a:key-a", "b:key-b" }));
    }

    [Test]
    public void Test_PoliciesJson_TakesOverWhenTheOperatorIsUpgraded_AndYieldsWhenItIsRolledBack()
    {
        WriteConfigMap("a");
        WriteKeyFiles("a");
        Start();

        WritePoliciesJson("a", "b");
        Assert.That(Reload(), Is.EqualTo(new[] { "a:key-a", "b:key-b" }));

        // An older operator replaces the Secret without the file.
        File.Delete(PoliciesJsonPath);
        Assert.That(Reload(), Is.EqualTo(new[] { "a:key-a" }));
    }

#if NET10_0_OR_GREATER // Before .NET 10 the JSON provider reads an empty array as a missing section.
    [Test]
    public void Test_AnEmptyPoliciesJson_RemovesTheLastPolicy_WhileTheConfigMapStillListsIt()
    {
        WriteConfigMap("a");
        WritePoliciesJson("a");
        Start();

        WritePoliciesJson();
        Assert.That(Reload(), Is.Empty);
    }
#endif

    [TestCase(false)]
    [TestCase(true)]
    public void Test_OtherSettings_MountedBesideThePolicies_AreRead(bool hasPoliciesJson)
    {
        WriteConfigMap("a");
        WriteKeyFiles("a");
        File.WriteAllText(Path.Combine(_directory, "secrets", "ConnectionStrings__Redis"), "redis:6379");
        if (hasPoliciesJson)
        {
            WritePoliciesJson("a");
        }

        Assert.That(Start(), Is.EqualTo(new[] { "a:key-a" }));
        Assert.That(_configuration.GetConnectionString("Redis"), Is.EqualTo("redis:6379"));
        Assert.That(_configuration["policies.json"], Is.Null);
    }

    [Test]
    public async Task Test_AChangedFile_IsPickedUpWithoutARestart()
    {
        WritePoliciesJson("a");
        Start();

        WritePoliciesJson("a", "b");

        for (var attempt = 0; attempt < 100 && Policies().Length < 2; attempt++)
        {
            await Task.Delay(100);
        }

        Assert.That(Policies(), Is.EqualTo(new[] { "a:key-a", "b:key-b" }));
    }

    private string PoliciesJsonPath => Path.Combine(_directory, "secrets", "policies.json");

    private string[] Start()
    {
        _configuration = new ConfigurationBuilder().AddPolicies(_directory).Build();
        _provider = new ServiceCollection()
            .AddHmacManager(_configuration.GetSection("HmacManager"))
            .BuildServiceProvider();

        return Policies();
    }

    private string[] Reload()
    {
        _configuration.Reload();
        return Policies();
    }

    private string[] Policies() => _provider.GetRequiredService<IHmacPolicyCollection>().Values
        .Select(policy => $"{policy.Name}:{Decode(policy.Keys.PrivateKey)}")
        .Order()
        .ToArray();

    private void WriteConfigMap(params string[] names) =>
        File.WriteAllText(Path.Combine(_directory, "config.json"), Render(names, includeKeys: false));

    private void WritePoliciesJson(params string[] names) =>
        File.WriteAllText(PoliciesJsonPath, Render(names, includeKeys: true));

    private void WriteKeyFiles(params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            File.WriteAllText(
                Path.Combine(_directory, "secrets", $"HmacManager__{i}__Keys__PrivateKey"), Encode($"key-{names[i]}"));
        }
    }

    private static string Render(string[] names, bool includeKeys) => System.Text.Json.JsonSerializer.Serialize(new
    {
        HmacManager = names.Select(name => new
        {
            Name = name,
            Keys = includeKeys
                ? new Dictionary<string, string> { ["PublicKey"] = PublicKey, ["PrivateKey"] = Encode($"key-{name}") }
                : new Dictionary<string, string> { ["PublicKey"] = PublicKey }
        })
    });

    private const string PublicKey = "eb8e9dae-08bd-4883-80fe-1d9a103b30b5";

    private static string Encode(string value) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));

    private static string Decode(string value) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value));
}
