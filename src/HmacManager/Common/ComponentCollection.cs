namespace HmacManager.Common;

/// <summary>
/// A class representing a generic <see cref="ComponentCollection{TComponent}"/>.
/// </summary>
public abstract class ComponentCollection<TComponent>
    : IComponentCollection<TComponent> 
        where TComponent : class
{
    /// <summary>
    /// A dictionary of components.
    /// </summary>
    protected readonly IDictionary<string, TComponent> Components = 
        new Dictionary<string, TComponent>();

    // Reads take it too: a policy collection is a singleton that can change while requests are
    // verified. Not a ConcurrentDictionary, which has no stable order, and the order of a scheme's
    // headers is part of the signature.
    private readonly object _componentsLock = new();

    /// <summary>
    /// Adds a <typeparamref name="TComponent"/> to the collection stored at the key name.
    /// </summary>
    /// <param name="name">A <c>string</c> representing the name of the component.</param>
    /// <param name="component">A <typeparamref name="TComponent"/>.</param>
    protected void Add(string name, TComponent component)
    {
        lock (_componentsLock)
        {
            if (!Components.ContainsKey(name))
            {
                Components.Add(name, component);
            }
        }
    }

    /// <summary>
    /// Throws if the collection already holds a component at the key name, for collections where
    /// <see cref="Add"/> skipping it would hide a change that never took effect.
    /// </summary>
    /// <param name="name">A <c>string</c> representing the name of the component.</param>
    /// <param name="message">The message to throw with.</param>
    private protected void ThrowIfExists(string name, string message)
    {
        lock (_componentsLock)
        {
            if (Components.ContainsKey(name))
            {
                throw new ArgumentException(message);
            }
        }
    }

    /// <summary>
    /// Removes a <typeparamref name="TComponent"/> from the collection stored at the key name.
    /// </summary>
    /// <param name="name">A <c>string</c> representing the name of the component.</param>
    protected void Remove(string name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            lock (_componentsLock)
            {
                Components.Remove(name);
            }
        }
    }

    /// <summary>
    /// Gets a <typeparamref name="TComponent"/> from the collection stored at the key name.
    /// </summary>
    /// <param name="name">A <c>string</c> representing the name of the component.</param>
    public TComponent? Get(string name)
    {
        lock (_componentsLock)
        {
            Components.TryGetValue(name, out var value);
            return value;
        }
    }

    /// <summary>
    /// Gets the entire <typeparamref name="TComponent"/> collection.
    /// </summary>
    public IReadOnlyCollection<TComponent> GetAll()
    {
        lock (_componentsLock)
        {
            return Components.Values.ToList().AsReadOnly();
        }
    }
}