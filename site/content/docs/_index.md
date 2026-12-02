---
title: Welcome to HmacManager
linkTitle: Documentation
description: Add HMAC authentication to an ASP.NET Core API, or enforce it across an Istio mesh.
weight: 1
---

HmacManager signs and verifies HTTP requests against named policies.
A policy holds a key pair, a hash algorithm, a replay window and, optionally, a set of schemes.
A request names the policy it was signed with, and the verifier recomputes the signature and compares.

The same model runs in three places: the NuGet package for ASP.NET Core, the npm client, and the ext-authz service for an Istio mesh.
Each one can sign and verify, and all three build the same signing content, so a request signed by any of them verifies in the other two.
A [shared fixture](concepts/signing-content/#cross-implementation-parity) keeps that true.

```csharp
builder.Services
    .AddAuthentication()
    .AddHmac(options =>
    {
        options.AddPolicy("MyPolicy", policy =>
        {
            policy.UsePublicKey(Guid.Parse("00000000-0000-0000-0000-000000000001"));
            policy.UsePrivateKey("zvg29s2cQ4idOqbUJWETOw==");
            policy.UseMemoryCache(maxAgeInSeconds: 300);
        });
    });
```

If you're new, [Getting started](getting-started/) installs one of the three and gets a request signed and verified.
[Concepts](concepts/) explains policies, schemes and the signing content, the vocabulary all three share, and is worth reading once.

{{< hm-children >}}
