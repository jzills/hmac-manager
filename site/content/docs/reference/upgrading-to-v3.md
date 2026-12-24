---
title: Upgrading to v3
description: What to change, and in which order, when you move to v3.0.0 of the .NET library or the npm client.
weight: 5
---

Version 3.0.0 of the .NET library and the npm client signs a new [format](../../concepts/signing-content/) by default.
The ext-authz service accepts it from v0.7.0.

## The order to upgrade in

1. Upgrade every **verifier** first. Verifiers on v3.0.0 accept requests from earlier signers, and earlier verifiers refuse the new format.
2. Upgrade the **signers**.
3. Once nothing signs the earlier format, [refuse it on each policy](../../concepts/signing-content/#moving-to-format-2). Until then, that format's weaknesses remain.

In Kubernetes, upgrade the operator to v0.4.0 before the service, and [apply the new CRD](../../kubernetes/hmacpolicy-crd/) by hand, because Helm does not upgrade one that is installed.
The new operator marks some policies `Invalid` that used to be `Ready`: ones with two schemes of one name, a scheme with no headers or a number out of range.
All requests for such a policy are refused until you fix it.
If a policy uses schemes, run the provider script from the chart's notes again, because it now forwards every scheme header.

## Requests that need both sides on v3.0.0

- **Bodies that are not plain UTF-8 text,** such as images, when the .NET library signs or verifies them. It used to hash the decoded text and now hashes the bytes.
- **Consolidated headers with an `&` or `%` in a policy or scheme name.** These characters are now escaped. A non-ASCII name needs v3.0.0 of the npm client.

## .NET library

These changes can stop your code from compiling:

- `INonceCache` has only `TryAddAsync`. The obsolete `SetAsync` and `ContainsAsync` are gone.
- `IHmacFactory.CreateAsync`, `HmacFactory.CreateAsync` and the `HmacBuilder` constructor take a `signingFormat`. Callers have to recompile, and implementers have to add the parameter.
- `IHmacSignatureProvider.ComputeSigningContentAsync` takes the request and an `HmacPartial`.

These change what your application does:

- **Duplicate names:** two policies with one name, or two schemes with one name in a policy, now throw at startup. The second used to be ignored.
- **Events:** `HmacEvents` passed to `AddHmac` with a configuration section now run. They used to be ignored, so an `OnValidateKeysAsync` that never ran can start refusing requests.
- **Reloads:** policies registered through `AddHmac` with a configuration section now [follow configuration changes](../../dotnet/configuration-binding/#reloading), and an empty array removes them all.
- **Signing failures:** `HttpClient` calls throw `HmacSigningException` for every signing failure, where a missing scheme header used to throw `MissingHeaderException`. A synchronous `Send` no longer wraps it in an `AggregateException`.
- **Signing twice:** signing a request that already has HMAC headers replaces them.
- **Repeated scheme headers:** the claim for a scheme header that was sent more than once holds all of its values.
- **Result names:** `HmacResult.Hmac` holds the policy and scheme names as you configured them.
- **Nonces:** `UseMemoryCache` keeps nonces in a cache of its own, not in the application's `IMemoryCache`.
- **Unusual paths:** a request whose path could be read as a different one, such as one with a backslash, is refused.
- **Metrics:** `hmac_manager.verifications` has a new outcome, `signing_format_refused`, and a new tag, `hmac_manager.signing_format`.

## npm client

These changes can stop your code from compiling:

- `NonceStore` has only `tryAdd`, which is now required.
- `MemoryNonceStore` has no `has` or `set`, and its constructor takes no argument.
- `HmacVerificationFailureReason` has two new values, `request-malformed` and `signing-format-refused`, which matters to an exhaustive `switch`.
- `SigningContentContext` has new required fields, which matters to code that creates one.

These change what your application does:

- **Other credentials:** `sign` fails if the request already has an `Authorization` header of another scheme.
- **Signing twice:** signing a request that already has HMAC headers replaces them.
- **Custom signing content:** an accessor that returns an empty string is a failure.
- **Nonce store errors:** `verify` returns `verification-error` where its promise used to reject.
- **Mounted Express middleware:** `fromNodeRequest` checks the path that was received, including the path your router is mounted at.
- **Refused requests:** `fromNodeRequest` no longer throws, and `verify` returns [`request-malformed`](../../client/verifying-requests/#requests-that-cannot-be-verified) for a request that cannot be checked. That includes a body you left out or passed already parsed.
