namespace HmacManager.Policies;

/// <summary>
/// An interface representing an <see cref="IHmacPolicyCollection"/>.
/// </summary>
public interface IHmacPolicyCollection
{
    /// <summary>
    /// Contains the entire collection of <see cref="HmacPolicy"/> objects.
    /// </summary>
    IReadOnlyCollection<HmacPolicy> Values { get; }

    /// <summary>
    /// Adds a specified <see cref="HmacPolicy"/> to the <see cref="HmacPolicyCollection"/>.
    /// </summary>
    /// <param name="policy">An <see cref="HmacPolicy"/>.</param>
    /// <exception cref="ArgumentException">
    /// Thrown by the built-in collections when a policy of the same name exists. To replace one,
    /// for example to rotate its key, remove it first.
    /// </exception>
    void Add(HmacPolicy policy);

    /// <summary>
    /// Removes a specified <see cref="HmacPolicy"/> from the <see cref="HmacPolicyCollection"/>.
    /// </summary>
    /// <param name="policy">The name of the policy to remove.</param>
    void Remove(string policy);
}