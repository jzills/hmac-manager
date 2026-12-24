import { connect, createServer } from "node:http2";
import type { AddressInfo } from "node:net";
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
    ["An_Absolute_Target_For_Another_Host", { url: "http://other.example.com/orders" }],
    ["A_Host_With_User_Info", { headers: { host: "evil@api.example.com" } }],
    ["A_Host_With_A_Path", { headers: { host: "api.example.com/admin" } }],
    ["A_Host_With_A_Fragment", { headers: { host: "api.example.com#x" } }],
    ["A_Host_With_A_Backslash", { headers: { host: "api.example.com\\x" } }],
    ["A_Host_With_An_Escape", { headers: { host: "%61pi.example.com" } }],
    ["Two_Hosts", { headers: { host: "api.example.com,evil" } }],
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
    ["http://api.example.com/orders?a=b", "http://api.example.com/orders?a=b"]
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

test.each([
    "/files/7/../../pay",
    "/files/7/%2e%2e/%2E./pay",
    "/files\\..\\pay",
    "/./pay",
    "/pay#/files/7",
    "/pay?x=1#&admin=true",
    "http://api.example.com/files/../pay"
])("FromNodeRequest_Rejects_A_Target_That_Resolves_To_Another_Path: %s", async (url) => {
    // The application routes on the target as it was sent, not on what it resolves to.
    const result = await verify(createNodeRequest({ url }));

    assert.equal(result.isSuccess, false);
    assert.equal(result.reason, "request-malformed");
});

test.each(["/a/%252e%252e/b", "/a..b/.well-known/x?p=/../q", "/a?x='b'&ids[]=1", "/"])(
    "FromNodeRequest_Keeps_A_Target_That_Names_The_Same_Path: %s", async (url) => {
        const result = await verify(createNodeRequest({ url }));

        assert.equal(result.reason, "headers-missing");
    });

test.each<[string, Record<string, string>, unknown]>([
    ["Left_Out", { "content-length": "13" }, undefined],
    ["Empty", { "content-length": "13" }, ""],
    ["Left_Out_Of_A_Chunked_Request", { "transfer-encoding": "chunked" }, undefined],
    ["Parsed", { "content-length": "13" }, { amount: 99 }],
    ["Parsed_As_An_Array", { "content-length": "13" }, [99]],
    ["Parsed_As_Nothing", { "content-length": "13" }, {}],
    ["Parsed_Without_A_Length", {}, { amount: 99 }]
])("FromNodeRequest_Rejects_A_Body_That_Is_%s", async (_, headers, body) => {
    const result = await verify(
        createNodeRequest({ method: "POST", headers: { host: "api.example.com", ...headers } }),
        { body: body as Uint8Array });

    assert.equal(result.reason, "request-malformed");
});

test.each<[string, Record<string, string>, Uint8Array | undefined]>([
    ["No_Body", {}, undefined],
    ["A_Zero_Length", { "content-length": "0" }, undefined],
    // What the body parsers of Express 4 leave where there was no body.
    ["No_Body_In_Express_4", {}, {} as Uint8Array],
    ["A_Zero_Length_In_Express_4", { "content-length": "0" }, {} as Uint8Array],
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

test("FromNodeRequest_Refuses_An_Http2_Request_Addressed_To_Two_Hosts", async () => {
    const result = await verify(createNodeRequest({
        headers: { ":authority": "other.example.com", host: "api.example.com" }
    }));

    assert.equal(result.reason, "request-malformed");
});

test.each([
    { ":authority": "api.example.com", host: "api.example.com:80" },
    { ":authority": "api.example.com:80", host: "API.example.com" }
])("FromNodeRequest_Reads_Hosts_That_Differ_By_The_Default_Port_As_The_Same: %o", headers => {
    assert.equal(new URL(fromNodeRequest(createNodeRequest({ headers })).url).host, "api.example.com");
});

test.each([
    { ":authority": "api.example.com", host: "api.example.com,evil.example" },
    { ":authority": "api.example.com,evil.example" },
    { ":authority": "api.example.com", host: "api.example.com:443" },
    { host: "evil.example@api.example.com" },
    { host: "api.example.com, evil.example" },
    { host: "api.ex\u00adample.com" }
])("FromNodeRequest_Refuses_A_Host_The_Application_Would_Read_Differently: %o", async headers => {
    assert.equal((await verify(createNodeRequest({ headers }))).reason, "request-malformed");
});

test.each([
    "http:///api.example.com/orders", "http://api.example.com:81/orders", "ws://evil.example/orders",
    "http://%61pi.example.com/orders", "http://user@api.example.com/orders", "*", "orders", ""
])("FromNodeRequest_Refuses_A_Target_The_Application_Would_Read_Differently: '%s'", async url => {
    assert.equal((await verify(createNodeRequest({ url }))).reason, "request-malformed");
});

test("FromNodeRequest_Reads_The_Whole_Path_Inside_Mounted_Express_Middleware", () => {
    const request = fromNodeRequest(createNodeRequest({ url: "/orders?page=2", originalUrl: "/admin/orders?page=2" }));

    assert.equal(request.url, "http://api.example.com/admin/orders?page=2");
});

test.each(["delete", "pOsT"])("FromNodeRequest_Refuses_A_Method_That_Request_Would_Rewrite: %s", async method => {
    assert.equal((await verify(createNodeRequest({ method }))).reason, "request-malformed");
});

test.each([new ArrayBuffer(1), [], new Date(), true, 5])(
    "FromNodeRequest_Refuses_A_Body_That_Is_Neither_Raw_Nor_An_Empty_Object: %o", async body => {
        assert.equal((await verify(createNodeRequest(), { body: body as never })).reason, "request-malformed");
    });

test("FromNodeRequest_Knows_An_Http2_Request_Has_A_Body_From_Its_Stream", async () => {
    // HTTP/2 has no transfer-encoding, and does not require a content-length.
    const server = createServer();
    const received = new Promise<string[]>(resolve => {
        const reasons: string[] = [];
        server.on("request", async (request, response) => {
            request.resume();
            reasons.push((await verify(request)).reason ?? "none");
            response.end();
            if (reasons.length === 2) {
                resolve(reasons);
            }
        });
    });

    await new Promise<void>(resolve => server.listen(0, "127.0.0.1", resolve));
    const client = connect(`http://127.0.0.1:${(server.address() as AddressInfo).port}`);
    try {
        for (const body of [undefined, "added"]) {
            const stream = client.request({ ":method": "POST", ":path": "/" }, { endStream: body === undefined });
            if (body !== undefined) {
                stream.end(body);
            }

            stream.resume();
            await new Promise(resolve => stream.on("close", resolve));
        }

        assert.deepEqual(await received, ["headers-missing", "request-malformed"]);
    } finally {
        client.close();
        server.close();
    }
});
