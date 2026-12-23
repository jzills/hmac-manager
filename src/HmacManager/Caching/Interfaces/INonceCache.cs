namespace HmacManager.Caching;

/// <summary>
/// Records the nonces of verified requests, so a captured request cannot be replayed
/// within its validity window.
/// </summary>
/// <remarks>
/// Derive from <see cref="NonceCache"/> rather than implementing this interface directly; it
/// computes each entry's expiry and refuses entries whose expiry has already passed, leaving
/// only the atomic claim to implement.
/// </remarks>
public interface INonceCache
{
    /// <summary>
    /// Claims a nonce for the rest of its request's validity window, if it has not been claimed already.
    /// </summary>
    /// <param name="nonce">The unique identifier for the nonce.</param>
    /// <param name="dateRequested">The date and time when the nonce was requested.</param>
    /// <param name="maxAge">The maximum age of a request under the policy the nonce was verified for.</param>
    /// <returns>
    /// <c>true</c> if the nonce was unclaimed and is now recorded; <c>false</c> if it was already
    /// claimed, or if <paramref name="dateRequested"/> plus <paramref name="maxAge"/> is not in the future.
    /// </returns>
    /// <remarks>
    /// An implementation must:
    /// <list type="bullet">
    /// <item>check and record in one atomic step, so two concurrent copies of a request cannot both be accepted;</item>
    /// <item>keep the entry until at least <paramref name="dateRequested"/> plus <paramref name="maxAge"/>,
    /// because the request's signature stays valid until then — round a TTL up to the store's resolution,
    /// since <c>RedisCache</c>, for one, truncates to whole seconds;</item>
    /// <item>return <c>false</c> rather than store an entry whose expiry has already passed — some stores
    /// throw on an expiry in the past.</item>
    /// </list>
    /// </remarks>
    Task<bool> TryAddAsync(Guid nonce, DateTimeOffset dateRequested, TimeSpan maxAge);
}
