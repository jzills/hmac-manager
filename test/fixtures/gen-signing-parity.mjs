// Generates signing-parity.json.
//
//   node test/fixtures/gen-signing-parity.mjs test/fixtures/signing-parity.json
//
// Run by hand, and only to add a case — regenerating after a change to either
// implementation would defeat the point of the fixture, which is to notice that change.
//
// Deliberately written against node:crypto and string concatenation only. It shares no
// code with the .NET library or the TypeScript client, so those two agreeing with it is
// evidence rather than a tautology. The format it encodes is the one documented at
// site/content/docs/concepts/signing-content.md:
//
//   METHOD:pathAndQuery:authority:dateRequestedMs:publicKey[:contentHash][:headerValues...]:nonce
import crypto from "node:crypto";
import { writeFileSync } from "node:fs";

const cases = [
    {
        name: "get-no-body-no-scheme",
        description: "The simplest request: a GET with no body and no scheme.",
        method: "GET",
        url: "https://api.example.com/api/orders",
        dateRequestedMs: 1700000000000,
        nonce: "3f1a9c62-5d84-4b7e-9a1f-0c2d8e6b4a55",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: []
    },
    {
        name: "get-with-query-and-port",
        description: "A query string, and a non-default port that is part of the authority.",
        method: "GET",
        url: "https://api.example.com:8443/api/orders?status=open&page=2",
        dateRequestedMs: 1700000001234,
        nonce: "c0a80101-1234-4abc-8def-0123456789ab",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: []
    },
    {
        name: "post-with-body",
        description: "A body, which contributes a content hash segment.",
        method: "POST",
        url: "https://api.example.com/api/orders",
        dateRequestedMs: 1700000002000,
        nonce: "9b2e7d41-6c35-4f88-a0d3-71e4f5c6b8a2",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: "{\"sku\":\"ABC-1\",\"quantity\":2}",
        headerValues: []
    },
    {
        name: "post-with-scheme-headers",
        description: "Scheme header values, which sit between the content hash and the nonce.",
        method: "POST",
        url: "https://api.example.com/api/orders",
        dateRequestedMs: 1700000003000,
        nonce: "5e8c1a90-3b72-4d61-9fe8-2a4c6d80b135",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: "{\"sku\":\"ABC-1\",\"quantity\":2}",
        headerValues: [
            { name: "X-Tenant-Id", value: "acme" },
            { name: "X-User-Id", value: "42" }
        ]
    },
    {
        name: "non-ascii-scheme-header",
        description:
            "A scheme header value above ASCII. The signing content is text and is hashed " +
            "as UTF-8; taking the low byte of each code unit instead would produce a " +
            "different signature here and an identical one in every other case.",
        method: "GET",
        url: "https://api.example.com/api/orders",
        dateRequestedMs: 1700000004000,
        nonce: "7d3f2b58-9e14-4c07-b6a5-38f091d2e4c6",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: [{ name: "X-Customer-Name", value: "Zoë Café" }]
    },
    {
        name: "uppercase-public-key",
        description:
            "A public key configured in uppercase. .NET holds it as a Guid, so the wire " +
            "form is the canonical lowercase one whatever case it was configured in; a " +
            "client that signed the configured string verbatim produced a different " +
            "signature from .NET for every request under that policy, and verified " +
            "happily against another copy of itself.",
        method: "GET",
        url: "https://api.example.com/api/orders",
        dateRequestedMs: 1700000007000,
        nonce: "b4c8e21f-7a03-4d95-8e16-5f2739ac0db4",
        publicKey: "EB8E9DAE-08BD-4883-80FE-1D9A103B30B5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: []
    },
    {
        name: "sha512",
        description: "SHA-512 for both the content hash and the signature.",
        method: "PUT",
        url: "https://api.example.com/api/orders/7",
        dateRequestedMs: 1700000005000,
        nonce: "a1b2c3d4-e5f6-4789-9abc-def012345678",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA512",
        signatureHashAlgorithm: "SHA512",
        body: "{\"quantity\":5}",
        headerValues: []
    },
    {
        name: "idn-host",
        description:
            "An internationalized domain name. Uri.Authority in .NET renders the host as " +
            "the Unicode it was given; Uri.IdnHost is the punycode form that actually " +
            "travels in the Host header, and the one the WHATWG URL parser always produces " +
            "for url.host. Signing Authority disagreed with every request to an IDN host.",
        method: "GET",
        url: "https://café.example.com/api/orders",
        dateRequestedMs: 1700000008000,
        nonce: "d4e5f607-1829-4a3b-8c5d-6e7f8091a2b3",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: []
    },
    {
        name: "ipv6-host",
        description:
            "An IPv6 literal, which keeps its brackets in the authority segment. Uri.IdnHost " +
            "strips them where Uri.Authority and URL.host both keep them, so deriving the " +
            "segment from IdnHost without re-adding them would sign the ambiguous " +
            "\"::1:8080\" and break a host that already verified.",
        method: "GET",
        url: "http://[::1]:8080/api/orders",
        dateRequestedMs: 1700000009000,
        nonce: "f1e2d3c4-b5a6-4978-8b1c-2d3e4f5a6b7c",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: []
    },
    {
        name: "sha1",
        description: "SHA-1, still selectable and therefore still part of the contract.",
        method: "DELETE",
        url: "https://api.example.com/api/orders/7",
        dateRequestedMs: 1700000006000,
        nonce: "0fedcba9-8765-4321-a0fe-dcba98765432",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA1",
        signatureHashAlgorithm: "SHA1",
        body: null,
        headerValues: []
    },
    {
        name: "binary-body",
        description:
            "A body that is not valid UTF-8, given as base64. The bytes themselves are hashed; " +
            "decoding them to text first gave .NET a different hash, and the same one for " +
            "different bodies",
        method: "POST",
        url: "https://api.example.com/api/files",
        dateRequestedMs: 1700000010000,
        nonce: "2c4e6a80-1b3d-4f5a-9c7e-8d0f2a4b6c8e",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        bodyBase64: "iVBORw0KGgr//gCA",
        headerValues: []
    },
    {
        name: "body-with-byte-order-mark",
        description:
            "A UTF-8 body that starts with a byte order mark, which is part of the body and is " +
            "hashed with it. Decoding to text dropped it",
        method: "POST",
        url: "https://api.example.com/api/files",
        dateRequestedMs: 1700000011000,
        nonce: "6e8a0c2d-4f5b-4a6c-8d9e-1f3b5d7f9a1c",
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        bodyBase64: "77u/eyJxdWFudGl0eSI6NX0=",
        headerValues: []
    }
];

const digestName = { SHA1: "sha1", SHA256: "sha256", SHA512: "sha512" };

const build = testCase => {
    const url = new URL(testCase.url);
    const segments = [
        testCase.method,
        `${url.pathname}${url.search}`,
        url.host,
        String(testCase.dateRequestedMs),
        // Lowercased: the segment is a GUID, and its wire form is the canonical
        // lowercase one. .NET gets that for free by holding the key as a Guid.
        testCase.publicKey.toLowerCase()
    ];

    const body = testCase.bodyBase64 !== undefined
        ? Buffer.from(testCase.bodyBase64, "base64")
        : testCase.body === null ? null : Buffer.from(testCase.body, "utf8");
    if (body !== null) {
        segments.push(crypto
            .createHash(digestName[testCase.contentHashAlgorithm])
            .update(body)
            .digest("base64"));
    }

    for (const headerValue of testCase.headerValues) {
        segments.push(headerValue.value);
    }

    segments.push(testCase.nonce);

    const signingContent = segments.join(":");
    const signature = crypto
        .createHmac(digestName[testCase.signatureHashAlgorithm],
            Buffer.from(testCase.privateKey, "base64"))
        .update(Buffer.from(signingContent, "utf8"))
        .digest("base64");

    return { ...testCase, signingContent, signature };
};

const fixture = {
    $comment:
        "Cross-implementation parity fixture. Both the .NET library (test/HmacManager.Tests) and the " +
        "TypeScript client (client/lib/test) build the signing content and signature from " +
        "the inputs below and must reproduce these exact strings. Generated by " +
        "site-independent code; see RELEASING.md and the signing-content docs. Do not edit " +
        "by hand — a change here is a change to the wire format.",
    cases: cases.map(build)
};

writeFileSync(process.argv[2], `${JSON.stringify(fixture, null, 4)}\n`);
console.log(`wrote ${fixture.cases.length} cases`);
