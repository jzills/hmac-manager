---
title: Verifying requests
description: Authenticating incoming requests in a Node service with the hmac-manager package.
weight: 3
---

`verify` is the other half of [`sign`](../signing-requests/): it takes an
incoming request, recomputes the signature from the policy's keys, and reports
whether the two match. A Node service can therefore both call an
HmacManager-protected API and be one, without a .NET hop or a mesh sidecar.

It runs the same checks in the same order as the .NET library, and rejects the
same requests — the two are held to one wire format by a
[shared fixture](../../concepts/signing-content/#cross-implementation-parity).

{{% hm-note kind="warn" %}}
Verification needs the private key, so it belongs on a server. A browser bundle
that can verify is a browser bundle that has published your shared secret — see
[where the private key lives](../install/#where-the-private-key-lives).
{{% /hm-note %}}

## The shape of it

```ts
import { HmacManagerFactory, HashAlgorithm } from "hmac-manager";

const verifier = new HmacManagerFactory([{
  name: "MyPolicy",
  publicKey: "00000000-0000-0000-0000-000000000001",
  privateKey: process.env.HMAC_PRIVATE_KEY!,
  contentHashAlgorithm: HashAlgorithm.SHA256,
  signatureHashAlgorithm: HashAlgorithm.SHA256,
  maxAgeInSeconds: 30,
  schemes: []
}]);

const result = await verifier.verify(request);

if (!result.isSuccess) {
  return new Response(null, { status: 401 });
}
```

`verify` on the **factory** is what a server wants. A verifier does not know
which policy a caller used until it reads the request, so resolving the policy
is part of verifying rather than something to do beforehand. `verify` on a
**manager** exists too, for when the policy is already fixed.

Like `sign`, it never throws. Every way a request can be wrong is an outcome.

## Why it failed

`result.reason` says which check rejected the request:

| Reason | Meaning |
| --- | --- |
| `request-malformed` | The request given to `fromNodeRequest` cannot be verified: a method such as `TRACE` or one not in uppercase, a target or `Host` that does not form a URL, a target that resolves to a different path, names another host or is `*`, no `Host` at all, an HTTP/2 `:authority` and `Host` that differ, a body on a GET or HEAD, or a body that was not passed as its raw bytes. |
| `headers-missing` | A header needed to verify was not sent — including a header a scheme covers. |
| `headers-malformed` | A header was sent but is unusable: a non-`Hmac` `Authorization`, a nonce that is not a UUID, a date that is not an integer. |
| `signing-format-refused` | The request is signed in a [format](../../concepts/signing-content/#moving-to-format-2) older than the policy's `minimumSigningFormat`. |
| `policy-not-found` | The request names a policy, or a scheme within one, that is not registered. |
| `expired` | Outside the validity window — too old, or dated in the future. |
| `replayed` | This nonce has already been used. |
| `signature-mismatch` | The signature does not match the one computed here. |
| `verification-error` | Computing the signature or claiming the nonce threw, for example because the nonce store cannot be reached. A fault on this side, not a rejected caller. |

{{% hm-note %}}
Log the reason; do not return it. The .NET library distinguishes these in its
logs and returns an undifferentiated failure over the wire, because a verifier
facing the open internet should not narrate why a forgery was rejected. A flat
401 is the right response, which is what the
[ext-authz service](../../kubernetes/ext-authz-service/) does.
{{% /hm-note %}}

Only `verification-error` is yours to fix. The rest are the caller's, and
`signature-mismatch` is usually a
[signing-content mismatch](../../concepts/signing-content/#things-that-break-a-match).

## Replay protection

Every accepted nonce is recorded so the same request cannot be sent twice
inside its window — the same mechanism as the
[.NET nonce cache](../../concepts/nonce-and-replay/). The default store is
in-process:

```ts
new HmacManagerFactory(policies); // MemoryNonceStore
```

{{% hm-note kind="warn" %}}
`MemoryNonceStore` is per-process. Behind a load balancer with two replicas, a
replayed request that lands on the instance that has not seen the nonce is
accepted, and the protection quietly does nothing. Any multi-replica deployment
needs a shared store.
{{% /hm-note %}}

Supply a shared store by implementing `NonceStore`. Verification calls only
`tryAdd`, which claims the nonce for the rest of its policy's window in one
atomic operation — this Redis example uses `SET … PX … NX`:

```ts
import { Redis } from "ioredis";
import { HmacManagerFactory } from "hmac-manager";
import type { NonceStore } from "hmac-manager";

const redis = new Redis(process.env.REDIS_URL!);

const store: NonceStore = {
  tryAdd: async (nonce, dateRequested, maxAgeInSeconds) => {
    // Dated from when the request was signed, in the window of the policy it was
    // verified for. A remainder that has run out means the window closed on the way.
    const remaining = Math.ceil(
      dateRequested.getTime() + maxAgeInSeconds * 1000 - Date.now());
    if (remaining <= 0) {
      return false;
    }

    const result = await redis.set(`hmac:nonce:${nonce}`, "1", "PX", remaining, "NX");
    return result === "OK";
  }
};

const verifier = new HmacManagerFactory(policies, false, store);
```

The check and the write have to be one atomic operation, as `NX` makes them here.
As separate calls, two concurrent copies of a request can both pass.

## Node, Express and friends

Runtimes with a native `Request` — Hono, Next.js route handlers, Deno, Bun,
Cloudflare Workers — pass it straight to `verify`. Node's `http` module, and
everything built on it, hands you an `IncomingMessage` instead.
`fromNodeRequest` converts one:

```ts
import { fromNodeRequest } from "hmac-manager";

const result = await verifier.verify(fromNodeRequest(req, { body: rawBody }));
```

It closes two traps, both of which otherwise surface as a
`signature-mismatch` indistinguishable from a forgery.

### The body must be the raw bytes

The content hash is over exactly what arrived. Once `express.json()` has run,
the raw bytes are gone and `JSON.stringify(req.body)` is *not* byte-identical
to what the caller signed — key order, whitespace and number formatting are all
free to differ. Capture the bytes during parsing:

```ts
app.use(express.json({
  verify: (req, _res, buf) => { (req as any).rawBody = buf; }
}));

app.use(async (req, res, next) => {
  const result = await verifier.verify(
    fromNodeRequest(req, { body: (req as any).rawBody }));

  if (!result.isSuccess) {
    console.warn("hmac rejected", { reason: result.reason });
    return res.sendStatus(401);
  }

  res.locals.hmac = result.headerValues;
  next();
});
```

### The path is the one that was received

Express removes the mount path from `req.url` inside middleware mounted at a path, such as `app.use("/admin", router)`.
The adapter reads `req.originalUrl` where it exists, so a request to `/admin/orders` verifies only if `/admin/orders` was signed.

### The origin must be the one the caller signed

The signing content covers the host, so the URL has to be rebuilt as the caller
addressed it. By default `fromNodeRequest` uses the `Host` header and whether
the socket is TLS.

Behind an ingress or load balancer that terminates TLS, that gives `http` where
the caller signed `https`. Opt in to the forwarded headers:

```ts
fromNodeRequest(req, { body: rawBody, trustProxy: true });
```

{{% hm-note kind="warn" %}}
`trustProxy` is off by default on purpose. `x-forwarded-proto` and
`x-forwarded-host` are ordinary request headers, so anything that can reach the
process directly can set them, and the process cannot tell whether a proxy
overwrote them. Turn it on only where one is guaranteed to.
{{% /hm-note %}}

Where neither is right — a Unix socket, or a proxy that rewrites `Host` —
name the origin outright:

```ts
fromNodeRequest(req, { body: rawBody, baseUrl: "https://api.example.com" });
```

### Requests that cannot be verified

Node accepts some requests that a Fetch `Request` cannot express, such as a
`TRACE` or a malformed `Host`, and a caller needs no signature to send one.
The adapter does not throw for them, so your middleware needs no `try` block:
`verify` rejects them with `request-malformed`, and `result.error` says why.

A GET or HEAD with a body is rejected the same way, because the signature
cannot be checked against the body.
So is a request whose body you did not pass, or passed in its parsed form.

## Scheme header values become claims

A [scheme](../schemes/) folds named header values into the signature, so they
cannot be altered in transit. On success they come back by name:

```ts
const result = await verifier.verify(request);

if (result.isSuccess) {
  const tenantId = result.headerValues!["X-Tenant-Id"];
}
```

These are the caller's claims about themselves that they committed to when they
signed — the .NET handler turns exactly these into `Claim`s. A request missing
one of them fails with `headers-missing`, because the signature covers a value
that is not there.

## Both ends must agree

Two settings are shared configuration rather than negotiated, and a mismatch
rejects every request:

- **Consolidated headers.** The second constructor argument must match the
  signer's. A verifier expecting `Hmac-Options` against a signer sending the
  individual headers reports `headers-missing`. See
  [headers](../../concepts/headers/).
- **The algorithms.** Different hash algorithms produce different signatures,
  reported as `signature-mismatch`.

`maxAgeInSeconds` is not shared: each end applies its own, and the shorter one
decides. A verifier configured tighter than its signers rejects requests that
were never late.

A signer whose clock is ahead of the verifier's is reported as `expired` too, whatever `maxAgeInSeconds` is.
See [when a client's clock runs fast](../../concepts/nonce-and-replay/#when-a-clients-clock-runs-fast).

## A runnable example

[`samples/NodeApiAuthentication`](https://github.com/jzills/hmac-manager/tree/main/samples/NodeApiAuthentication)
is a Node API doing all of the above, called by a Node client and a .NET client —
including the replay and tampering cases, so you can watch them be refused.
