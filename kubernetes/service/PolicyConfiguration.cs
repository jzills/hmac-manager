using Microsoft.Extensions.Primitives;

namespace HmacManager.Kubernetes;

internal static class PolicyConfigurationExtensions
{
    /// <summary>
    /// Adds the policies the operator publishes under <paramref name="directory"/>, and any other
    /// setting mounted beside them.
    /// </summary>
    public static IConfigurationBuilder AddPolicies(this IConfigurationBuilder builder, string directory) =>
        builder.Add(new PolicyConfigurationSource(directory));
}

internal sealed class PolicyConfigurationSource(string directory) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new PolicyConfigurationProvider(directory);
}

/// <summary>
/// Reads the policy set from <c>secrets/policies.json</c>, one file that holds each policy together
/// with its private key, or from the two separate sources that preceded it when there is no such file.
/// </summary>
/// <remarks>
/// The earlier sources are <c>config.json</c>, from a ConfigMap, and one key file per policy, from a
/// Secret. They are written and mounted separately and matched by array index, so between one
/// changing and the other catching up a policy can be read with another policy's key. An operator
/// older than this service still writes only those, and a hand-mounted configuration may use them.
///     <para>
///         The two forms are never layered. Configuration merges arrays by index, so a policy that is
///         only in the older source would otherwise survive its removal from the newer one.
///     </para>
/// </remarks>
internal sealed class PolicyConfigurationProvider : ConfigurationProvider, IDisposable
{
    private const string SectionName = "HmacManager";
    private const string CombinedFileName = "policies.json";

    private readonly IConfigurationRoot _combined;
    private readonly IConfigurationRoot _separate;
    private readonly IDisposable[] _subscriptions;
    private readonly object _locker = new();

    public PolicyConfigurationProvider(string directory)
    {
        var secrets = Path.Combine(directory, "secrets");

        _combined = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(secrets, CombinedFileName), optional: true, reloadOnChange: true)
            .Build();

        // Key files are named to match the "HmacManager:{i}:Keys:PrivateKey" path, with KeyPerFile's
        // default "__" delimiter.
        _separate = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(directory, "config.json"), optional: true, reloadOnChange: true)
            .AddKeyPerFile(secrets, optional: true, reloadOnChange: true)
            .Build();

        _subscriptions =
        [
            ChangeToken.OnChange(_combined.GetReloadToken, OnSourceChanged),
            ChangeToken.OnChange(_separate.GetReloadToken, OnSourceChanged)
        ];
    }

    public override void Load()
    {
        _combined.Reload();
        _separate.Reload();
        Refresh();
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        (_combined as IDisposable)?.Dispose();
        (_separate as IDisposable)?.Dispose();
    }

    private void OnSourceChanged()
    {
        Refresh();
        OnReload();
    }

    private static bool IsPolicies(string key) =>
        key.Equals(SectionName, StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(SectionName + ConfigurationPath.KeyDelimiter, StringComparison.OrdinalIgnoreCase);

    private void Refresh()
    {
        lock (_locker)
        {
            // Present even when the array is empty, which is how the last policy is removed.
            var hasCombined = _combined.GetChildren().Any(section => section.Key == SectionName);

            // A deployment without the chart can mount other settings beside the policies, such as
            // ConnectionStrings__Redis in the Secret, so those are kept. The policies come from one
            // source only. Values only: an intermediate key has none, and recording it as null would
            // read as an explicit null.
            Data = _separate.AsEnumerable()
                .Where(entry => entry.Key != CombinedFileName && !IsPolicies(entry.Key))
                .Concat((hasCombined ? _combined : _separate).GetSection(SectionName).AsEnumerable())
                .Where(entry => entry.Value is not null)
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
        }
    }
}
