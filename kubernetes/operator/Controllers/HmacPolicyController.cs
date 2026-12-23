using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using HmacManager.Operator.Diagnostics;
using HmacManager.Operator.Entities;
using HmacManager.Operator.Rendering;
using k8s.Models;
using KubeOps.Abstractions.Rbac;
using KubeOps.Abstractions.Reconciliation;
using KubeOps.Abstractions.Reconciliation.Controller;
using KubeOps.KubernetesClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HmacManager.Operator.Controllers;

/// <summary>
/// Reconciles <see cref="V1HmacPolicy"/> resources into the aggregate ConfigMap + Secret the
/// hmac-manager pods mount and hot-reload. Reconciliation is set-based: any change rebuilds the
/// whole aggregate from all policies in the namespace. The Secret carries the complete set in one
/// file, so a verifier never sees a policy without its own key.
/// </summary>
[EntityRbac(typeof(V1HmacPolicy), Verbs = RbacVerb.All)]
[EntityRbac(typeof(V1ConfigMap), typeof(V1Secret), Verbs = RbacVerb.Get | RbacVerb.List | RbacVerb.Create | RbacVerb.Update)]
public sealed class HmacPolicyController : IEntityController<V1HmacPolicy>
{
    // Each rebuild lists every policy and then overwrites the same two objects, and KubeOps only
    // serializes reconciles of the same resource. Without this, a rebuild holding an older list can
    // write last and restore a policy that was deleted in the meantime. Static because KubeOps
    // resolves a controller per reconcile.
    private static readonly SemaphoreSlim RebuildLock = new(1, 1);

    // What each namespace was last given, only to tell whether a recheck changed it. Guarded by
    // RebuildLock.
    private static readonly Dictionary<string, string> LastPublished = [];

    private readonly IKubernetesClient _client;
    private readonly ILogger<HmacPolicyController> _logger;
    private readonly OperatorOptions _options;
    private readonly PolicyConfigRenderer _renderer;

    public HmacPolicyController(
        IKubernetesClient client,
        ILogger<HmacPolicyController> logger,
        IOptions<OperatorOptions> options)
    {
        _client = client;
        _logger = logger;
        _options = options.Value;
        _renderer = new PolicyConfigRenderer(_options.NonceCacheType);
    }

    public async Task<ReconciliationResult<V1HmacPolicy>> ReconcileAsync(V1HmacPolicy entity, CancellationToken cancellationToken)
    {
        var @namespace = ResolveNamespace(entity);

        OperatorLog.ReconcileTriggered(_logger, @namespace, "an update", entity.Metadata.Name);
        await RebuildAsync(@namespace, cancellationToken);

        return ReconciliationResult<V1HmacPolicy>.Success(entity);
    }

    public async Task<ReconciliationResult<V1HmacPolicy>> DeletedAsync(V1HmacPolicy entity, CancellationToken cancellationToken)
    {
        var @namespace = ResolveNamespace(entity);

        // The deleted policy is already absent from the list, so rebuilding drops it from the aggregate.
        OperatorLog.ReconcileTriggered(_logger, @namespace, "the deletion", entity.Metadata.Name);
        await RebuildAsync(@namespace, cancellationToken);

        return ReconciliationResult<V1HmacPolicy>.Success(entity);
    }

    /// <summary>
    /// Rebuilds without an event to prompt it, because nothing reports a change to a referenced
    /// Secret. Logs only what differs from the last rebuild, so a cluster at rest stays quiet.
    /// </summary>
    internal Task RecheckAsync(string @namespace, CancellationToken cancellationToken) =>
        RebuildAsync(@namespace, cancellationToken, isRecheck: true);

    private string ResolveNamespace(V1HmacPolicy entity) =>
        !string.IsNullOrEmpty(_options.WatchNamespace)
            ? _options.WatchNamespace!
            : entity.Metadata.NamespaceProperty ?? _client.GetCurrentNamespace();

    private async Task RebuildAsync(string @namespace, CancellationToken cancellationToken, bool isRecheck = false)
    {
        await RebuildLock.WaitAsync(cancellationToken);
        try
        {
            await RebuildCoreAsync(@namespace, isRecheck, cancellationToken);
        }
        finally
        {
            RebuildLock.Release();
        }
    }

    private async Task RebuildCoreAsync(string @namespace, bool isRecheck, CancellationToken cancellationToken)
    {
        var policies = await _client.ListAsync<V1HmacPolicy>(@namespace, cancellationToken: cancellationToken);
        var resolved = new List<ResolvedPolicy>();
        var statuses = new List<(V1HmacPolicy Policy, string Phase, string? Message)>();

        // Iterate in list order. PolicyConfigRenderer imposes the canonical ordering that aligns the
        // config array with the key-file indices, so there is no need to sort here as well.
        foreach (var policy in policies)
        {
            var (privateKey, logUnresolved) = await ResolvePrivateKeyAsync(policy, @namespace, cancellationToken);
            var (isValid, message) = PolicyValidation.Validate(
                policy.Metadata.Name, policy.Spec.PublicKey, privateKey, PolicyMapper.ToResolvedSchemes(policy),
                policy.Spec.ClockSkewInSeconds, policy.Spec.MinimumSigningFormat, policy.Spec.Nonce.MaxAgeInSeconds);

            if (isValid)
            {
                resolved.Add(PolicyMapper.ToResolvedPolicy(policy, privateKey!));
            }
            else if (!isRecheck || policy.Status?.Phase != "Invalid" || policy.Status.Message != message)
            {
                logUnresolved?.Invoke();
                OperatorLog.PolicyInvalid(_logger, policy.Metadata.Name, @namespace, message);
            }

            statuses.Add((policy, isValid ? "Ready" : "Invalid", isValid ? null : message));
        }

        var rendered = _renderer.Render(resolved);

        // The Secret first: on its own it is the whole policy set. The ConfigMap is only read by
        // verifiers older than policies.json, which pair it with the Secret's key files.
        await SaveSecretAsync(@namespace, rendered, cancellationToken);
        await SaveConfigMapAsync(@namespace, rendered.ConfigJson, cancellationToken);

        // Only now, so that a policy is not reported as Ready before a verifier can read it.
        await UpdateStatusesAsync(statuses, cancellationToken);

        // Rewritten above even when nothing changed, which restores either object if it was edited or
        // deleted. The API server ignores an update that changes nothing.
        var isUnchanged = LastPublished.TryGetValue(@namespace, out var last) && last == rendered.PoliciesJson;
        LastPublished[@namespace] = rendered.PoliciesJson;
        if (isRecheck && isUnchanged)
        {
            return;
        }

        OperatorLog.ReconcileCompleted(
            _logger, @namespace, resolved.Count, policies.Count, _options.ConfigMapName, _options.SecretName);

        if (resolved.Count == 0)
        {
            OperatorLog.ReconciledToEmptyPolicySet(_logger, @namespace);
        }
    }

    /// <summary>A DNS subdomain, which is what Kubernetes requires the name of a Secret to be.</summary>
    private static readonly Regex SecretName = new(@"^[a-z0-9]([-a-z0-9]*[a-z0-9])?(\.[a-z0-9]([-a-z0-9]*[a-z0-9])?)*\z");

    private async Task<(string? PrivateKey, Action? LogUnresolved)> ResolvePrivateKeyAsync(V1HmacPolicy policy, string @namespace, CancellationToken cancellationToken)
    {
        // Both failures below end up as the same "no private key available" status message, so each
        // comes with a way to log the detail the status cannot carry — which reference, and which key.
        var reference = policy.Spec.PrivateKeySecretRef;
        if (reference is null || string.IsNullOrEmpty(reference.Name) || string.IsNullOrEmpty(reference.Key))
        {
            return (null, () =>
                OperatorLog.PrivateKeyReferenceMissing(_logger, policy.Metadata.Name, @namespace));
        }

        // A name no Secret can have is not looked up. The client puts it in the request path as it
        // is, so "secret/key" asks for something the operator has no access to, and that failure
        // would stop every policy from being published. Any other failure should do exactly that:
        // it says nothing about the Secret, and leaving the policy out would revoke its key.
        var secret = SecretName.IsMatch(reference.Name)
            ? await _client.GetAsync<V1Secret>(reference.Name, @namespace, cancellationToken)
            : null;
        if (secret?.Data is null || !secret.Data.TryGetValue(reference.Key, out var value))
        {
            return (null, () => OperatorLog.PrivateKeyNotResolved(
                _logger, policy.Metadata.Name, @namespace, reference.Name, reference.Key));
        }

        return (Encoding.UTF8.GetString(value), null);
    }

    /// <summary>
    /// Writes every status before reporting that one failed, so a conflict on one policy does not
    /// leave the others out of date. The failure still fails the reconcile, which is then retried.
    /// </summary>
    private async Task UpdateStatusesAsync(
        IEnumerable<(V1HmacPolicy Policy, string Phase, string? Message)> statuses, CancellationToken cancellationToken)
    {
        ExceptionDispatchInfo? failure = null;
        foreach (var (policy, phase, message) in statuses)
        {
            try
            {
                await UpdateStatusIfChangedAsync(policy, phase, message, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        failure?.Throw();
    }

    private async Task UpdateStatusIfChangedAsync(V1HmacPolicy policy, string phase, string? message, CancellationToken cancellationToken)
    {
        policy.Status ??= new V1HmacPolicy.PolicyStatus();

        // Only write when something actually changed, so we don't re-trigger reconciliation for no
        // reason. ObservedGeneration is part of that comparison: a spec edit that keeps the policy
        // valid leaves phase/message unchanged, but the status must still advance to the generation
        // we just observed — otherwise clients gating on observedGeneration == generation never see
        // the reconcile.
        if (!TryApplyStatus(policy.Status, phase, message, policy.Metadata.Generation ?? 0))
        {
            return;
        }

        await _client.UpdateStatusAsync(policy, cancellationToken);

        OperatorLog.StatusUpdated(_logger, policy.Metadata.Name, phase, policy.Status.ObservedGeneration);
    }

    /// <summary>
    /// Applies the desired <paramref name="phase"/>, <paramref name="message"/> and
    /// <paramref name="generation"/> onto <paramref name="status"/> in place, returning
    /// <c>true</c> when a field actually changed (and a status write is therefore needed).
    /// ObservedGeneration is compared and advanced alongside phase/message so a valid-to-valid
    /// spec edit still records the generation the operator has observed.
    /// </summary>
    internal static bool TryApplyStatus(V1HmacPolicy.PolicyStatus status, string phase, string? message, long generation)
    {
        if (status.Phase == phase && status.Message == message && status.ObservedGeneration == generation)
        {
            return false;
        }

        status.Phase = phase;
        status.Message = message;
        status.ObservedGeneration = generation;
        return true;
    }

    private Task SaveConfigMapAsync(string @namespace, string configJson, CancellationToken cancellationToken) =>
        _client.SaveAsync(new V1ConfigMap
        {
            ApiVersion = "v1",
            Kind = "ConfigMap",
            Metadata = new V1ObjectMeta { Name = _options.ConfigMapName, NamespaceProperty = @namespace },
            Data = new Dictionary<string, string> { ["config.json"] = configJson },
        }, cancellationToken);

    private Task SaveSecretAsync(string @namespace, RenderResult rendered, CancellationToken cancellationToken) =>
        _client.SaveAsync(new V1Secret
        {
            ApiVersion = "v1",
            Kind = "Secret",
            Metadata = new V1ObjectMeta { Name = _options.SecretName, NamespaceProperty = @namespace },
            Data = rendered.KeyFiles
                .Append(new KeyValuePair<string, string>("policies.json", rendered.PoliciesJson))
                .ToDictionary(entry => entry.Key, entry => Encoding.UTF8.GetBytes(entry.Value)),
        }, cancellationToken);
}
