import { assert, test } from "vitest";
import { fromNodeRequest, FromNodeRequestOptions, NodeRequestLike } from "../src/node/from-node-request";
import HmacManagerFactory from "../src/hmac-manager-factory";
import HmacPolicy from "../src/components/hmac-policy";
import HashAlgorithm from "../src/hash-algorithm";

const policy: HmacPolicy = {
    name: "Policy-A",
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: btoa("thisIsMySuperCoolPrivateKey"),
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes: []
};

const verify = (request: NodeRequestLike, options?: FromNodeRequestOptions) =>
    new HmacManagerFactory([policy]).verify(fromNodeRequest(request, options));

const createNodeRequest = (overrides: Partial<NodeRequestLike> = {}): NodeRequestLike => ({
    url: "/api/weatherforecast",
    method: "GET",
    headers: { host: "api.example.com" },
    ...overrides
});

test("FromNodeRequest_Builds_The_Url_From_The_Host_Header", async () => {
    const request = fromNodeRequest(createNodeRequest());

    assert.equal(request.url, "http://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Keeps_The_Query_String", async () => {
    const request = fromNodeRequest(createNodeRequest({ url: "/api/weatherforecast?days=3" }));

    assert.equal(request.url, "http://api.example.com/api/weatherforecast?days=3");
});

test("FromNodeRequest_Uses_Https_When_Tls_Terminated_Here", async () => {
    const request = fromNodeRequest(createNodeRequest({ socket: { encrypted: true } }));

    assert.equal(request.url, "https://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Ignores_Forwarded_Headers_By_Default", async () => {
    // Left on by default these are trivially spoofable: they are ordinary request
    // headers, so anything that can reach the process directly can set them, and the
    // host is inside the signature.
    const request = fromNodeRequest(createNodeRequest({
        headers: {
            host: "api.example.com",
            "x-forwarded-proto": "https",
            "x-forwarded-host": "evil.example.com"
        }
    }));

    assert.equal(request.url, "http://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Honours_Forwarded_Headers_When_Trusted", async () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: {
            host: "internal.svc.cluster.local",
            "x-forwarded-proto": "https",
            "x-forwarded-host": "api.example.com"
        }
    }), { trustProxy: true });

    assert.equal(request.url, "https://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Takes_The_Client_Facing_Host_From_A_Proxy_Chain", async () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: {
            host: "internal.svc.cluster.local",
            "x-forwarded-host": "api.example.com, inner.example.com"
        }
    }), { trustProxy: true });

    assert.equal(request.url, "http://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Takes_The_Client_Facing_Proto_From_A_Proxy_Chain", async () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: {
            host: "api.example.com",
            "x-forwarded-proto": "https, http"
        }
    }), { trustProxy: true });

    assert.equal(request.url, "https://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Finds_The_Host_Whatever_Its_Casing", async () => {
    // Node lowercases incoming header names, so this only matters for something else
    // shaped like an IncomingMessage — where the alternative is "no Host header" on a
    // request that plainly has one.
    const request = fromNodeRequest(createNodeRequest({ headers: { Host: "api.example.com" } }));

    assert.equal(request.url, "http://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Prefers_An_Explicit_BaseUrl", async () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: { host: "internal:8080", "x-forwarded-host": "evil.example.com" }
    }), { baseUrl: "https://api.example.com", trustProxy: true });

    assert.equal(request.url, "https://api.example.com/api/weatherforecast");
});

test("FromNodeRequest_Says_Why_When_The_Origin_Cannot_Be_Determined", async () => {
    // Better than defaulting to localhost: the signature would fail to match and the
    // rejection would look exactly like a forgery. Not thrown, because an HTTP/1.0 caller
    // may leave Host out.
    const result = await verify(createNodeRequest({ headers: {} }));

    assert.equal(result.reason, "request-malformed");
    assert.match((result.error as Error).message, /baseUrl/);
});

test("FromNodeRequest_Throws_On_A_BaseUrl_That_Is_Not_A_Url", async () => {
    // The server's own configuration, so worth failing on at the first request.
    assert.throws(() => fromNodeRequest(createNodeRequest(), { baseUrl: "api.example.com" }));
});

test.each([
    ["A_Method_Fetch_Refuses", { method: "TRACE" }],
    ["A_Host_That_Is_Not_One", { headers: { host: "a b" } }],
    ["An_Absolute_Target_That_Does_Not_Parse", { url: "http://" }],
    ["A_Header_Name_Fetch_Refuses", { headers: { host: "api.example.com", "bad name": "x" } }]
])("FromNodeRequest_Rejects_Rather_Than_Throws_On_%s", async (_, overrides) => {
    const result = await verify(createNodeRequest(overrides));

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "request-malformed");
    assert.instanceOf(result.error, Error);
});

test("FromNodeRequest_A_Clone_Of_An_Unusable_Request_Still_Fails", async () => {
    const request = fromNodeRequest(createNodeRequest({ method: "TRACE" })).clone();

    assert.isFalse((await new HmacManagerFactory([policy]).verify(request)).isSuccess);
});

test("FromNodeRequest_An_Unusable_Request_Fails_On_A_Manager_Too", async () => {
    const manager = new HmacManagerFactory([policy]).create("Policy-A")!;
    const result = await manager.verify(fromNodeRequest(createNodeRequest({ method: "TRACE" })));

    assert.equal(result.reason, "request-malformed");
});

test.each([
    ["//", "http://api.example.com//"],
    ["//orders/1?a=b", "http://api.example.com//orders/1?a=b"],
    ["http://other.example.com/orders?a=b", "http://api.example.com/orders?a=b"]
])("FromNodeRequest_Keeps_The_Origin_For_The_Target_%s", async (url, expected) => {
    assert.equal(fromNodeRequest(createNodeRequest({ url })).url, expected);
});

test("FromNodeRequest_Carries_The_Headers_Across", async () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: { host: "api.example.com", "x-tenant-id": "acme" }
    }));

    assert.equal(request.headers.get("X-Tenant-Id"), "acme");
});

test("FromNodeRequest_Carries_A_Repeated_Header_Across", async () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: { host: "api.example.com", "x-tag": ["a", "b"] }
    }));

    assert.equal(request.headers.get("X-Tag"), "a, b");
});

test("FromNodeRequest_Carries_A_String_Body_Across", async () => {
    const body = JSON.stringify({ city: "Wellington" });
    const request = fromNodeRequest(
        createNodeRequest({ method: "POST" }),
        { body });

    assert.equal(await request.text(), body);
});

test("FromNodeRequest_Carries_Raw_Bytes_Across_Unchanged", async () => {
    // The bytes matter, not their meaning: the content hash is over exactly what arrived,
    // so re-serialising a parsed body would produce a different hash and a signature that
    // does not match.
    const body = new TextEncoder().encode('{"city":"Wellington","days":3}');
    const request = fromNodeRequest(
        createNodeRequest({ method: "POST" }),
        { body });

    assert.equal(await request.text(), '{"city":"Wellington","days":3}');
});

test.each(["GET", "HEAD"])("FromNodeRequest_Rejects_A_Body_On_A_%s", async method => {
    // Dropping it would verify the request without the body, and leave the application
    // holding one the signature never covered.
    const result = await verify(createNodeRequest({ method }), { body: "added" });

    assert.equal(result.reason, "request-malformed");
});

test("FromNodeRequest_Accepts_An_Empty_Body_On_A_Get", async () => {
    // What a server that buffers every request passes for one that had no body.
    const request = fromNodeRequest(createNodeRequest(), { body: new Uint8Array() });

    assert.equal(request.url, "http://api.example.com/api/weatherforecast");
    assert.isNull(request.body);
});


test.each<[string, Record<string, string>, unknown]>([
    ["Left_Out", { "content-length": "13" }, undefined],
    ["Empty", { "content-length": "13" }, ""],
    ["Left_Out_Of_A_Chunked_Request", { "transfer-encoding": "chunked" }, undefined],
    ["Parsed", { "content-length": "13" }, { amount: 99 }],
    ["Parsed_As_An_Array", { "content-length": "13" }, [99]]
])("FromNodeRequest_Rejects_A_Body_That_Is_%s", async (_, headers, body) => {
    const result = await verify(
        createNodeRequest({ method: "POST", headers: { host: "api.example.com", ...headers } }),
        { body: body as Uint8Array });

    assert.equal(result.reason, "request-malformed");
});

test.each<[string, Record<string, string>, Uint8Array | undefined]>([
    ["No_Body", {}, undefined],
    ["A_Zero_Length", { "content-length": "0" }, undefined],
    ["An_Empty_Chunked_Body", { "transfer-encoding": "chunked" }, new Uint8Array()]
])("FromNodeRequest_Accepts_%s", async (_, headers, body) => {
    const result = await verify(
        createNodeRequest({ method: "POST", headers: { host: "api.example.com", ...headers } }), { body });

    assert.equal(result.reason, "headers-missing");
});

test("FromNodeRequest_Reads_The_Origin_Of_An_Http2_Request", () => {
    const request = fromNodeRequest(createNodeRequest({
        headers: { ":authority": "api.example.com", ":method": "GET", ":path": "/x", ":scheme": "https", accept: "a/b" },
        socket: { encrypted: true }
    }));

    assert.equal(request.url, "https://api.example.com/api/weatherforecast");
    assert.equal(request.headers.get("accept"), "a/b");
});
