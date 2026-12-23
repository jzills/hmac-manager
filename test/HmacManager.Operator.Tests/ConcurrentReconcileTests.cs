using System.Reflection;
using System.Text;
using HmacManager.Operator.Controllers;
using HmacManager.Operator.Entities;
using k8s.Models;
using KubeOps.KubernetesClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace HmacManager.Operator.Tests;

/// <summary>
/// KubeOps reconciles different policies at the same time, and every reconcile rewrites the same
/// aggregate. One that listed the policies before a deletion must not write after it.
/// </summary>
[TestFixture]
public class ConcurrentReconcileTests
{
    [Test]
    public async Task An_older_rebuild_that_finishes_last_does_not_restore_a_deleted_policy()
    {
        var client = DispatchProxy.Create<IKubernetesClient, FakeClient>();
        var cluster = (FakeClient)(object)client;
        var deleted = cluster.AddPolicy("deleted");
        var kept = cluster.AddPolicy("kept");

        // The first rebuild lists both policies, then stalls on its first Secret read.
        var older = CreateController(client).ReconcileAsync(kept, default);
        await cluster.FirstSecretRead.Task;

        cluster.Policies.Remove(deleted);
        var newer = CreateController(client).DeletedAsync(deleted, default);

        // Without serialization the newer rebuild completes here, before the older one writes.
        await Task.WhenAny(newer, Task.Delay(TimeSpan.FromMilliseconds(250)));
        cluster.ReleaseFirstSecretRead.SetResult();
        await Task.WhenAll(older, newer);

        Assert.That(cluster.ConfigJson, Does.Contain("\"kept\"").And.Not.Contain("\"deleted\""));
        Assert.That(cluster.PoliciesJson, Does.Contain("\"kept\"").And.Not.Contain("\"deleted\""));
    }

    // A controller each, as KubeOps resolves one per reconcile.
    private static HmacPolicyController CreateController(IKubernetesClient client) => new(
        client,
        NullLogger<HmacPolicyController>.Instance,
        Options.Create(new OperatorOptions { WatchNamespace = "test" }));

    public class FakeClient : DispatchProxy
    {
        private int _secretReads;

        public List<V1HmacPolicy> Policies { get; } = [];
        public TaskCompletionSource FirstSecretRead { get; } = new();
        public TaskCompletionSource ReleaseFirstSecretRead { get; } = new();
        public string? ConfigJson { get; private set; }
        public string? PoliciesJson { get; private set; }

        public V1HmacPolicy AddPolicy(string name)
        {
            var policy = new V1HmacPolicy
            {
                Metadata = new V1ObjectMeta { Name = name, NamespaceProperty = "test" },
                Spec = new V1HmacPolicy.PolicySpec
                {
                    PublicKey = Guid.NewGuid().ToString(),
                    PrivateKeySecretRef = new V1HmacPolicy.SecretKeyReference { Name = name, Key = "key" }
                }
            };

            Policies.Add(policy);
            return policy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name, args![0])
            {
                case ("ListAsync", _):
                    return Task.FromResult<IList<V1HmacPolicy>>(Policies.ToList());
                case ("GetAsync", _):
                    return ReadSecretAsync();
                case ("UpdateStatusAsync", V1HmacPolicy policy):
                    return Task.FromResult(policy);
                case ("SaveAsync", V1ConfigMap configMap):
                    ConfigJson = configMap.Data["config.json"];
                    return Task.FromResult(configMap);
                case ("SaveAsync", V1Secret secret):
                    PoliciesJson = Encoding.UTF8.GetString(secret.Data["policies.json"]);
                    return Task.FromResult(secret);
                default:
                    throw new NotSupportedException(method.ToString());
            }
        }

        private async Task<V1Secret?> ReadSecretAsync()
        {
            if (Interlocked.Increment(ref _secretReads) == 1)
            {
                FirstSecretRead.SetResult();
                await ReleaseFirstSecretRead.Task;
            }

            var privateKey = Convert.ToBase64String(Encoding.UTF8.GetBytes("private-key"));
            return new V1Secret { Data = new Dictionary<string, byte[]> { ["key"] = Encoding.UTF8.GetBytes(privateKey) } };
        }
    }
}
