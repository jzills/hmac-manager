using System.Runtime.ExceptionServices;
using HmacManager.Operator.Diagnostics;
using HmacManager.Operator.Entities;
using KubeOps.KubernetesClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HmacManager.Operator.Controllers;

/// <summary>
/// Rebuilds the aggregate on an interval, so that a Secret created after the policy that references
/// it, or a key rotated in place, takes effect. The controller only hears about changes to
/// <see cref="V1HmacPolicy"/> resources.
/// </summary>
/// <remarks>
/// One rebuild for the whole namespace rather than a requeue per policy: every rebuild reads every
/// referenced Secret, so requeueing each policy would make the reads grow with the square of their
/// number.
/// </remarks>
internal sealed class SecretRecheckService(
    IServiceScopeFactory scopes,
    IOptions<OperatorOptions> options,
    ILogger<SecretRecheckService> logger) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RecheckAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // The next tick tries again. Letting it escape would stop the operator.
                OperatorLog.RecheckFailed(logger, exception, Interval.TotalSeconds);
            }
        }
    }

    internal async Task RecheckAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var controller = ActivatorUtilities.CreateInstance<HmacPolicyController>(scope.ServiceProvider);

        ExceptionDispatchInfo? failure = null;
        foreach (var @namespace in await GetNamespacesAsync(scope.ServiceProvider, cancellationToken))
        {
            try
            {
                await controller.RecheckAsync(@namespace, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Reported once the other namespaces have had their turn.
                failure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        failure?.Throw();
    }

    private async Task<IEnumerable<string>> GetNamespacesAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(options.Value.WatchNamespace))
        {
            return [options.Value.WatchNamespace];
        }

        var client = services.GetRequiredService<IKubernetesClient>();
        var policies = await client.ListAsync<V1HmacPolicy>(cancellationToken: cancellationToken);
        return policies.Select(policy => policy.Metadata.NamespaceProperty).Distinct();
    }
}
