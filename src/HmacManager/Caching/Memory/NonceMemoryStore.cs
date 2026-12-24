using Microsoft.Extensions.Caching.Memory;

namespace HmacManager.Caching.Memory;

/// <summary>
/// The memory cache the built-in <see cref="NonceMemoryCache"/> stores nonces in, one per container.
/// </summary>
/// <remarks>
/// Not the application's own <see cref="IMemoryCache"/>: a size limit on it rejects entries that
/// have no size and silently drops those that do not fit, and compacting it evicts live nonces.
/// A nonce that is dropped is one a request can be replayed with.
/// </remarks>
internal sealed class NonceMemoryStore : IDisposable
{
    public IMemoryCache Cache { get; } = new MemoryCache(new MemoryCacheOptions());

    public void Dispose() => Cache.Dispose();
}
