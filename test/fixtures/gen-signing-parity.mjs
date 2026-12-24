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
//
// A case with "signingFormat: 2" is in the second format instead, one field per line, and its
// signature is the value sent on the wire, which starts with "2.".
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
    },
    ...[
        {
            name: "format-2-get-no-body-no-scheme",
            description: "Format 2 with neither a scheme nor a body, whose lines stay and are empty",
            method: "GET",
            url: "https://api.example.com/orders?page=2",
            dateRequestedMs: 1723651200000,
            nonce: "6f9619ff-8b86-d011-b42d-00c04fc964ff"
        },
        {
            name: "format-2-scheme-headers-with-colons",
            description:
                "Format 2 with a scheme whose values contain colons, and header names configured in " +
                "mixed case, which are signed in lowercase",
            method: "GET",
            url: "https://api.example.com/api/orders",
            dateRequestedMs: 1700000012000,
            nonce: "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d",
            scheme: "UserScheme",
            headerValues: [
                { name: "X-Account", value: "acme:admin" },
                { name: "x-ROLE", value: "user" }
            ]
        },
        {
            name: "format-2-post-with-scheme-and-body",
            description: "Format 2 with every field present, on a non-default port",
            method: "POST",
            url: "https://api.example.com:8443/api/orders",
            dateRequestedMs: 1700000013000,
            nonce: "1b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e",
            body: "{\"sku\":\"ABC-1\",\"quantity\":2}",
            scheme: "UserScheme",
            headerValues: [{ name: "X-Account", value: "acme" }]
        },
        {
            name: "format-2-non-ascii",
            description:
                "Format 2 with names and a header value above ASCII, hashed as UTF-8, and an " +
                "internationalized host",
            method: "GET",
            url: "https://café.example.com/api/orders",
            dateRequestedMs: 1700000014000,
            nonce: "2c3d4e5f-6a7b-4c8d-ae9f-1a2b3c4d5e6f",
            policy: "Café",
            scheme: "支付",
            headerValues: [{ name: "X-Customer-Name", value: "Zoë" }]
        },
        {
            name: "format-2-binary-body-sha512",
            description: "Format 2 with a binary body, SHA-512 and a public key configured in uppercase",
            method: "PUT",
            url: "https://api.example.com/api/files/7",
            dateRequestedMs: 1700000015000,
            nonce: "3d4e5f6a-7b8c-4d9e-bfa0-2b3c4d5e6f7a",
            publicKey: "EB8E9DAE-08BD-4883-80FE-1D9A103B30B5",
            contentHashAlgorithm: "SHA512",
            signatureHashAlgorithm: "SHA512",
            bodyBase64: "iVBORw0KGgr//gCA"
        },
        {
            name: "format-2-url-characters",
            description: "Format 2 with characters that .NET and WHATWG URL parsers escape differently",
            method: "GET",
            url: "https://api.example.com/a[1]|b/it's?filter={\"a\":\"b|c\"}&ids[]=1&name='x'^`",
            dateRequestedMs: 1700000016000,
            nonce: "4e5f6a7b-8c9d-4e0f-8a1b-3c4d5e6f7a8b"
        },
        {
            name: "format-2-url-escapes",
            description: "Format 2 with escapes of unreserved characters, lowercase escapes and an escaped percent",
            method: "GET",
            url: "https://api.example.com/%41%7ejoe/caf%c3%a9/a%2fb/100%25/a%252Fb?u=%7Ejoe&e=joe%40example.com&s=a+b%20c",
            dateRequestedMs: 1700000017000,
            nonce: "5f6a7b8c-9d0e-4f1a-9b2c-4d5e6f7a8b9c"
        },
        {
            name: "format-2-empty-query",
            description: "Format 2 with a query that is empty, whose delimiter only one parser keeps",
            method: "GET",
            url: "https://api.example.com/orders?",
            dateRequestedMs: 1700000018000,
            nonce: "6a7b8c9d-0e1f-4a2b-8c3d-5e6f7a8b9c0d"
        }
    ].map(testCase => ({
        signingFormat: 2,
        policy: "PaymentsApi",
        scheme: null,
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: "SHA256",
        signatureHashAlgorithm: "SHA256",
        body: null,
        headerValues: [],
        ...testCase
    }))
];

const digestName = { SHA1: "sha1", SHA256: "sha256", SHA512: "sha512" };

const build = testCase => {
    const url = new URL(testCase.url);
    const body = testCase.bodyBase64 !== undefined
        ? Buffer.from(testCase.bodyBase64, "base64")
        : testCase.body === null ? null : Buffer.from(testCase.body, "utf8");
    const contentHash = body === null ? null : crypto
        .createHash(digestName[testCase.contentHashAlgorithm])
        .update(body)
        .digest("base64");

    const signingContent = testCase.signingFormat === 2
        ? buildFormat2(testCase, url, contentHash)
        : buildFormat1(testCase, url, contentHash);
    const signature = crypto
        .createHmac(digestName[testCase.signatureHashAlgorithm],
            Buffer.from(testCase.privateKey, "base64"))
        .update(Buffer.from(signingContent, "utf8"))
        .digest("base64");

    return {
        ...testCase,
        signingContent,
        signature: testCase.signingFormat === 2 ? `2.${signature}` : signature
    };
};

// Decoded and encoded again segment by segment, where the two implementations rewrite escapes.
const respell = (text, literal) => text
    .split(/(%[0-9a-f]{2})/i)
    .map(part => {
        const isEscape = /^%[0-9a-f]{2}$/i.test(part);
        const kept = isEscape ? /[\w.~-]/ : new RegExp(`[\\w.~${literal}-]`);
        return [...(isEscape ? Buffer.from(part.slice(1), "hex") : Buffer.from(part, "utf8"))]
            .map(byte => kept.test(String.fromCharCode(byte))
                ? String.fromCharCode(byte)
                : "%" + Buffer.from([byte]).toString("hex").toUpperCase())
            .join("");
    })
    .join("");

const buildFormat2 = (testCase, url, contentHash) => [
    "hmac-manager-2",
    testCase.method,
    respell(url.pathname, "/:@!$&()*+,;=") + (url.search && `?${respell(url.search.slice(1), "/?:@!$&()*+,;=")}`),
    url.host,
    testCase.dateRequestedMs,
    testCase.nonce,
    testCase.publicKey.toLowerCase(),
    testCase.policy,
    testCase.scheme ?? "",
    contentHash ?? "",
    ...testCase.headerValues.map(({ name, value }) => `${name.toLowerCase()}:${value}`)
].join("\n");

const buildFormat1 = (testCase, url, contentHash) => {
    const segments = [
        testCase.method,
        `${url.pathname}${url.search}`,
        url.host,
        String(testCase.dateRequestedMs),
        // Lowercased: the segment is a GUID, and its wire form is the canonical
        // lowercase one. .NET gets that for free by holding the key as a Guid.
        testCase.publicKey.toLowerCase()
    ];

    if (contentHash !== null) {
        segments.push(contentHash);
    }

    for (const headerValue of testCase.headerValues) {
        segments.push(headerValue.value);
    }

    segments.push(testCase.nonce);

    return segments.join(":");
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
