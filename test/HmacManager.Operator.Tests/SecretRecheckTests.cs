using System.Reflection;
using System.Text;
using HmacManager.Operator.Controllers;
using HmacManager.Operator.Entities;
using k8s.Models;
using KubeOps.KubernetesClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace HmacManager.Operator.Tests;

/// <summary>
/// A policy can exist before the Secret it references, and a key can change inside that Secret.
/// Neither raises an event on the policy, so a recheck has to find them.
/// </summary>
[TestFixture]
public class SecretRecheckTests
{
    private const string Key1 = "Zmlyc3Qta2V5";
    private const string Key2 = "c2Vjb25kLWtleQ==";

    private FakeCluster _cluster = null!;
    private RecordingLoggerProvider _logs = null!;
    private ServiceProvider _provider = null!;

    [TearDown]
    public void TearDown() => _provider.Dispose();

    [TestCase(true)]
    [TestCase(false)]
    public async Task A_secret_created_after_its_policy_then_changed_is_picked_up(bool watchesOneNamespace)
    {
        SetUp(watchesOneNamespace);
        await RecheckAsync();
        Assert.That(_cluster.Policy.Status!.Phase, Is.EqualTo("Invalid"));

        _cluster.PrivateKey = Key1;
        await RecheckAsync();
        Assert.That(_cluster.Policy.Status.Phase, Is.EqualTo("Ready"));
        Assert.That(_cluster.PoliciesJson, Does.Contain(Key1));

        _cluster.PrivateKey = Key2;
        await RecheckAsync();
        Assert.That(_cluster.PoliciesJson, Does.Contain(Key2.TrimEnd('=')).And.Not.Contain(Key1));
    }

    [Test]
    public async Task A_recheck_logs_only_when_something_changed()
    {
        SetUp(watchesOneNamespace: true);

        await RecheckAsync();
        Assert.That(_logs.TakeEventIds(), Is.SupersetOf(new[] { 2100, 2102, 2001, 2002 }));

        await RecheckAsync();
        Assert.That(_logs.TakeEventIds(), Is.Empty);

        _cluster.PrivateKey = Key1;
        await RecheckAsync();
        Assert.That(_logs.TakeEventIds(), Does.Contain(2001).And.Not.Contain(2100));

        await RecheckAsync();
        Assert.That(_logs.TakeEventIds(), Is.Empty);
    }

    [Test]
    public async Task A_policy_is_not_ready_until_it_is_published()
    {
        SetUp(watchesOneNamespace: true);
        _cluster.PrivateKey = Key1;
        _cluster.FailsToSaveSecret = true;

        Assert.ThrowsAsync<InvalidOperationException>(RecheckAsync);
        Assert.That(_cluster.StatusUpdates, Is.Empty);

        _cluster.FailsToSaveSecret = false;
        await RecheckAsync();
        Assert.That(_cluster.StatusUpdates, Is.EqualTo(new[] { "late:Ready" }));
    }

    [Test]
    public void A_status_that_cannot_be_written_does_not_hold_the_other_policies_back()
    {
        SetUp(watchesOneNamespace: true);
        _cluster.PrivateKey = Key1;
        _cluster.Others.Add(CreatePolicy("other", _cluster.Policy.Metadata.NamespaceProperty));
        _cluster.FailsToUpdateStatusOf = "late";

        Assert.ThrowsAsync<InvalidOperationException>(RecheckAsync);
        Assert.That(_cluster.PoliciesJson, Does.Contain("\"late\"").And.Contain("\"other\""));
        Assert.That(_cluster.StatusUpdates, Is.EqualTo(new[] { "other:Ready" }));
    }

    [TestCase("my-secret/key")]
    [TestCase("..")]
    [TestCase("My_Secret")]
    [TestCase("secret ")]
    public async Task A_name_no_secret_can_have_does_not_hold_the_other_policies_back(string name)
    {
        SetUp(watchesOneNamespace: true);
        _cluster.PrivateKey = Key1;
        var mistyped = CreatePolicy("mistyped", _cluster.Policy.Metadata.NamespaceProperty);
        mistyped.Spec.PrivateKeySecretRef!.Name = name;
        _cluster.Others.Add(mistyped);

        await RecheckAsync();

        Assert.That(_cluster.PoliciesJson, Does.Contain("\"late\"").And.Not.Contain("\"mistyped\""));
        Assert.That(_cluster.StatusUpdates, Is.EqualTo(new[] { "late:Ready", "mistyped:Invalid" }));
    }

    [Test]
    public void A_secret_that_cannot_be_read_leaves_the_published_policies_alone()
    {
        SetUp(watchesOneNamespace: true);
        _cluster.PrivateKey = Key1;
        _cluster.FailsToReadSecret = "late";

        Assert.ThrowsAsync<InvalidOperationException>(RecheckAsync);
        Assert.That(_cluster.PoliciesJson, Is.Null);
    }

    [Test]
    public void A_namespace_that_fails_does_not_hold_the_others_back()
    {
        SetUp(watchesOneNamespace: false);
        _cluster.PrivateKey = Key1;
        _cluster.FailsToReadSecret = "late";
        _cluster.Others.Add(CreatePolicy("other", $"test-{Guid.NewGuid():N}"));

        Assert.ThrowsAsync<InvalidOperationException>(RecheckAsync);
        Assert.That(_cluster.PoliciesJson, Does.Contain("\"other\"").And.Not.Contain("\"late\""));
    }

    // The namespace is unique because the controller remembers what it last published to each.
    private void SetUp(bool watchesOneNamespace)
    {
        var @namespace = $"test-{Guid.NewGuid():N}";
        var client = DispatchProxy.Create<IKubernetesClient, FakeCluster>();
        _cluster = (FakeCluster)(object)client;
        _cluster.Policy = CreatePolicy("late", @namespace);

        _logs = new RecordingLoggerProvider();
        _provider = new ServiceCollection()
            .AddSingleton(client)
            .AddLogging(logging => logging.AddProvider(_logs))
            .Configure<OperatorOptions>(options => options.WatchNamespace = watchesOneNamespace ? @namespace : null)
            .AddSingleton<SecretRecheckService>()
            .BuildServiceProvider();
    }

    private static V1HmacPolicy CreatePolicy(string name, string @namespace) => new()
    {
        Metadata = new V1ObjectMeta { Name = name, NamespaceProperty = @namespace },
        Spec = new V1HmacPolicy.PolicySpec
        {
            PublicKey = Guid.NewGuid().ToString(),
            PrivateKeySecretRef = new V1HmacPolicy.SecretKeyReference { Name = name, Key = "key" }
        }
    };

    private Task RecheckAsync() => _provider.GetRequiredService<SecretRecheckService>().RecheckAsync(default);

    public class FakeCluster : DispatchProxy
    {
        public V1HmacPolicy Policy { get; set; } = null!;
        public string? PrivateKey { get; set; }
        public string? PoliciesJson { get; private set; }
        public List<V1HmacPolicy> Others { get; } = [];
        public List<string> StatusUpdates { get; } = [];
        public bool FailsToSaveSecret { get; set; }
        public string? FailsToUpdateStatusOf { get; set; }
        public string? FailsToReadSecret { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name, args![0])
            {
                case ("ListAsync", _):
                    return Task.FromResult<IList<V1HmacPolicy>>(new[] { Policy }.Concat(Others)
                        .Where(policy => args[0] is not string @namespace || policy.Metadata.NamespaceProperty == @namespace)
                        .ToList());
                // As the API server answers for a path that is not a Secret's.
                case ("GetAsync", string name) when name == FailsToReadSecret || name.Contains('/') || name == "..":
                    return Task.FromException<V1Secret?>(new InvalidOperationException("Forbidden"));
                case ("GetAsync", _):
                    return Task.FromResult(PrivateKey is null
                        ? null
                        : new V1Secret { Data = new Dictionary<string, byte[]> { ["key"] = Encoding.UTF8.GetBytes(PrivateKey) } });
                case ("UpdateStatusAsync", V1HmacPolicy policy) when policy.Metadata.Name == FailsToUpdateStatusOf:
                    return Task.FromException<V1HmacPolicy>(new InvalidOperationException("conflict"));
                case ("UpdateStatusAsync", V1HmacPolicy policy):
                    StatusUpdates.Add($"{policy.Metadata.Name}:{policy.Status!.Phase}");
                    return Task.FromResult(policy);
                case ("SaveAsync", V1ConfigMap configMap):
                    return Task.FromResult(configMap);
                case ("SaveAsync", V1Secret) when FailsToSaveSecret:
                    return Task.FromException<V1Secret>(new InvalidOperationException("quota"));
                case ("SaveAsync", V1Secret secret):
                    PoliciesJson = Encoding.UTF8.GetString(secret.Data["policies.json"]);
                    return Task.FromResult(secret);
                default:
                    throw new NotSupportedException(method.ToString());
            }
        }
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        private readonly List<int> _eventIds = [];

        public int[] TakeEventIds()
        {
            var taken = _eventIds.ToArray();
            _eventIds.Clear();
            return taken;
        }

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Dispose() { }

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _eventIds.Add(eventId.Id);
            }
        }
    }
}
