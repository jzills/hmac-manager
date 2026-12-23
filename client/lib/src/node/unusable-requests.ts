/**
 * Stand-ins for Node requests that cannot be expressed as a Fetch `Request`, with why.
 *
 * Node's HTTP parser accepts requests the Fetch types refuse: a `TRACE`, a target or a
 * `Host` that does not form a URL. An unauthenticated caller chooses all of those, so
 * throwing on them hands the caller a way to raise an exception in the server, and an
 * exception nobody caught ends a Node process. The adapter returns a stand-in instead,
 * and `verify` reports it as a rejected request like any other.
 *
 * Held here rather than on the request, so nothing arriving over the network can claim or
 * clear the mark. A stand-in also carries no headers, so one that loses its mark — by being
 * cloned, say — still fails to verify.
 */
const reasons = new WeakMap<Request, Error>();

/**
 * Creates a stand-in for a request that cannot be verified.
 *
 * @param reason - Why the request is unusable, for the verifier to report.
 */
export const createUnusableRequest = (reason: Error): Request => {
    const request = new Request("http://unusable.invalid/");
    reasons.set(request, reason);
    return request;
};

/**
 * Why a request is unusable, or `undefined` if it is an ordinary one.
 */
export const getUnusableReason = (request: Request): Error | undefined => reasons.get(request);
