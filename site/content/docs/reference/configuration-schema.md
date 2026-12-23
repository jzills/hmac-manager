---
title: Configuration schema
description: The JSON shape an IConfigurationSection binds to.
weight: 4
---

The section passed to `AddHmac` or `AddHmacManager` binds to an **array** of
policies.

```json
[
  {
    "Name": "Some_Policy",
    "Keys": {
      "PublicKey": "37e3e675-370a-4ba9-af74-68f99b539f03",
      "PrivateKey": "zvg29s2cQ4idOqbUJWETOw=="
    },
    "Algorithms": {
      "ContentHashAlgorithm": "SHA256",
      "SigningHashAlgorithm": "HMACSHA256"
    },
    "Nonce": {
      "CacheType": "Memory",
      "MaxAgeInSeconds": 100
    },
    "Schemes": [
      {
        "Name": "Some_Scheme",
        "Headers": [
          {
            "Name": "Some_Header_1",
            "ClaimType": "Header_1_ClaimType"
          }
        ]
      }
    ]
  }
]
```

| Property | Values |
| --- | --- |
| `Name` | Policy name, matched against the `Hmac-Policy` header |
| `Keys.PublicKey` | A GUID string |
| `Keys.PrivateKey` | A base64-encoded string |
| `Algorithms.ContentHashAlgorithm` | `SHA1`, `SHA256`, `SHA512` |
| `Algorithms.SigningHashAlgorithm` | `HMACSHA1`, `HMACSHA256`, `HMACSHA512` |
| `Nonce.CacheType` | `Memory`, `Distributed` |
| `Nonce.MaxAgeInSeconds` | Replay window, in seconds |
| `ClockSkewInSeconds` | How far ahead of the verifier's clock [a request may be dated](../../concepts/nonce-and-replay/#when-a-clients-clock-runs-fast), in seconds; defaults to `0` |
| `SigningFormat` | [Signing format](../../concepts/signing-content/#moving-to-format-2) to sign with, `1` or `2`; defaults to `2` |
| `MinimumSigningFormat` | Oldest signing format to accept, `1` or `2`; defaults to `1` |
| `Schemes[].Name` | Scheme name, matched against the `Hmac-Scheme` header |
| `Schemes[].Headers[].Name` | Header name |
| `Schemes[].Headers[].ClaimType` | Claim the header maps to; defaults to the header name |

Values are validated when the policy is built, so an invalid key or algorithm
fails at startup rather than on the first request.

`Distributed` uses the registered `IDistributedCache`. If none is registered,
it falls back to an in-process one that no other instance shares, which is
logged at startup as event 1203 — see
[nonce and replay](../../concepts/nonce-and-replay/#which-cache).

{{% hm-note kind="warn" %}}
`PrivateKey` is a shared secret and `appsettings.json` is committed. Supply it
from user secrets, an environment variable or a secret store and let
configuration composition merge it in.
{{% /hm-note %}}

See [configuration binding](../../dotnet/configuration-binding/) for how to
wire it up, including reload behaviour.
