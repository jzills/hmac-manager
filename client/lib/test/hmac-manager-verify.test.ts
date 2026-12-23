import { assert, test, vi } from "vitest";
import { HmacAuthenticationDefaults } from "../src/hmac-authentication-defaults";
import HmacManagerFactory from "../src/hmac-manager-factory";
import MemoryNonceStore from "../src/caching/memory-nonce-store";
import HmacPolicy from "../src/components/hmac-policy";
import HashAlgorithm from "../src/hash-algorithm";

const PrivateKey = btoa("thisIsMySuperCoolPrivateKey");
const Url = "https://localhost:7216/api/weatherforecast";

const createPolicy = (overrides: Partial<HmacPolicy> = {}): HmacPolicy => ({
    name: "Policy-A",
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: PrivateKey,
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes: [],
    ...overrides
});

/**
 * A signer and a verifier that share a policy but nothing else, which is the arrangement
 * being tested — two processes agreeing only on configuration.
 */
const createPair = (policy: HmacPolicy = createPolicy(), isConsolidated: boolean = false) => ({
    signer: new HmacManagerFactory([policy], isConsolidated),
    verifier: new HmacManagerFactory([policy], isConsolidated)
});

/** Rebuilds a signed request against a different URL or method, keeping its headers. */
const tamper = (request: Request, url: string = request.url, method: string = request.method) =>
    new Request(url, { method, headers: request.headers });

test("HmacManager_Verify_Accepts_A_Request_It_Signed", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    const signingResult = await signer.create("Policy-A")!.sign(request);
    assert.isTrue(signingResult.isSuccess);

    const result = await verifier.verify(request);

    assert.isTrue(result.isSuccess);
    assert.isUndefined(result.reason);
    assert.equal(result.hmac?.policy, "Policy-A");
    assert.equal(result.hmac?.signature, signingResult.hmac?.signature);
});

test("HmacManager_Verify_Accepts_A_Signed_Request_With_A_Body", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url, {
        method: "POST",
        body: JSON.stringify({ city: "Wellington", days: 3 })
    });

    await signer.create("Policy-A")!.sign(request);
    const result = await verifier.verify(request);

    assert.isTrue(result.isSuccess);
});

test("HmacManager_Verify_Leaves_The_Request_Body_Readable", async () => {
    const { signer, verifier } = createPair();
    const body = JSON.stringify({ city: "Wellington" });
    const request = new Request(Url, { method: "POST", body });

    await signer.create("Policy-A")!.sign(request);
    await verifier.verify(request);

    // Verification reads the body to hash it. Doing that on the request itself rather
    // than a clone would leave the handler that called verify with a consumed stream.
    assert.equal(await request.text(), body);
});

test("HmacManager_Verify_Rejects_A_Tampered_Path", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    const result = await verifier.verify(tamper(request, "https://localhost:7216/api/admin"));

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "signature-mismatch");
});

test("HmacManager_Verify_Rejects_A_Tampered_Query_String", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(`${Url}?days=3`);

    await signer.create("Policy-A")!.sign(request);
    const result = await verifier.verify(tamper(request, `${Url}?days=30`));

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "signature-mismatch");
});

test("HmacManager_Verify_Rejects_A_Tampered_Method", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    const result = await verifier.verify(tamper(request, Url, "DELETE"));

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "signature-mismatch");
});

test("HmacManager_Verify_Rejects_A_Tampered_Body", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url, { method: "POST", body: JSON.stringify({ amount: 10 }) });

    await signer.create("Policy-A")!.sign(request);

    const tampered = new Request(Url, {
        method: "POST",
        headers: request.headers,
        body: JSON.stringify({ amount: 10000 })
    });

    const result = await verifier.verify(tampered);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "signature-mismatch");
});

test("HmacManager_Verify_Rejects_A_Signature_Made_With_A_Different_Private_Key", async () => {
    const signer = new HmacManagerFactory([createPolicy()]);
    const verifier = new HmacManagerFactory([createPolicy({ privateKey: btoa("aDifferentKey") })]);

    const request = new Request(Url);
    await signer.create("Policy-A")!.sign(request);

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "signature-mismatch");
});

test("HmacManager_Verify_Rejects_An_Unsigned_Request", async () => {
    const { verifier } = createPair();

    const result = await verifier.verify(new Request(Url));

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "headers-missing");
});

test("HmacManager_Verify_Rejects_A_Malformed_Authorization_Header", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    request.headers.set(HmacAuthenticationDefaults.Headers.Authorization, "Bearer abc123");

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "headers-malformed");
});

test("HmacManager_Verify_Rejects_A_Nonce_That_Is_Not_A_Uuid", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    request.headers.set(HmacAuthenticationDefaults.Headers.Nonce, "not-a-uuid");

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "headers-malformed");
});

test("HmacManager_Verify_Accepts_An_Uppercase_Nonce", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);

    // The signature was computed over the lowercase nonce sign() generated. Uppercasing
    // the header the way a third-party signer's Guid.ToString("D").ToUpper() might is
    // only safe to accept if the verifier normalizes back to the same casing before
    // recomputing -- otherwise this is indistinguishable from a tampered nonce.
    const nonce = request.headers.get(HmacAuthenticationDefaults.Headers.Nonce)!;
    request.headers.set(HmacAuthenticationDefaults.Headers.Nonce, nonce.toUpperCase());

    const result = await verifier.verify(request);

    assert.isTrue(result.isSuccess);
});

test("HmacManager_Verify_Rejects_A_DateRequested_That_Is_Not_A_Number", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    request.headers.set(HmacAuthenticationDefaults.Headers.DateRequested, "yesterday");

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "headers-malformed");
});

test("HmacManager_Verify_Rejects_A_Signature_Older_Than_The_Policy_Window", async () => {
    const { signer, verifier } = createPair(createPolicy({ maxAgeInSeconds: 5 }));
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    request.headers.set(
        HmacAuthenticationDefaults.Headers.DateRequested,
        (Date.now() - 6000).toString());

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "expired");
});

test.each([4999, 5000, 5001])("HmacManager_Verify_Reports_A_Window_Closing_During_Computation_As_Expired_At_%i_ms", async elapsed => {
    const start = new Date("2026-01-01T00:00:00Z");
    let verifying = false;
    let computedDuringVerification = false;
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(start);

    try {
        const policy = createPolicy({
            maxAgeInSeconds: 5,
            signingContentAccessor: async context => {
                if (verifying) {
                    computedDuringVerification = true;
                    vi.setSystemTime(start.getTime() + elapsed);
                }
                return `${context.nonce}:${context.dateRequested.getTime()}`;
            }
        });
        const store = {
            has: vi.fn(async () => false),
            set: vi.fn(async () => {}),
            tryAdd: vi.fn(async (_nonce: string, _dateRequested: Date, _maxAgeInSeconds: number) => true)
        };
        const signer = new HmacManagerFactory([policy]);
        const verifier = new HmacManagerFactory([policy], false, store);
        const request = new Request(Url);
        assert.isTrue((await signer.create("Policy-A")!.sign(request)).isSuccess);

        verifying = true;
        const result = await verifier.verify(request);

        assert.isTrue(computedDuringVerification);
        assert.equal(result.isSuccess, elapsed < 5000);
        assert.equal(result.reason, elapsed < 5000 ? undefined : "expired");
        // A lapsed nonce never reaches the store; a live one is claimed with the policy's window.
        assert.equal(store.tryAdd.mock.calls.length, elapsed < 5000 ? 1 : 0);
        if (elapsed < 5000) {
            assert.equal(store.tryAdd.mock.calls[0][2], 5);
        }
        assert.equal(store.has.mock.calls.length, 0);
        assert.equal(store.set.mock.calls.length, 0);
    } finally {
        vi.useRealTimers();
    }
});

test("HmacManager_Verify_Reports_A_Replay_Whose_Store_Round_Trip_Crosses_The_Window_As_Replayed", async () => {
    // The replay arrives with 5 ms of its window left and the shared store takes 10 ms to
    // refuse it. The window has closed by the time the answer comes back, but the store
    // refused a nonce it already held: that is a replay, and it must not be filed as one
    // of the ordinary clock-skew expiries.
    const start = new Date("2026-01-01T00:00:00Z");
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(start);

    try {
        const policy = createPolicy({ maxAgeInSeconds: 5 });
        const inner = new MemoryNonceStore();
        let latency = 0;
        const store = {
            has: async () => false,
            set: async () => {},
            tryAdd: async (nonce: string, dateRequested: Date, maxAgeInSeconds: number) => {
                const claimed = await inner.tryAdd(nonce, dateRequested, maxAgeInSeconds);
                vi.setSystemTime(Date.now() + latency);
                return claimed;
            }
        };
        const signer = new HmacManagerFactory([policy]);
        const verifier = new HmacManagerFactory([policy], false, store);
        const request = new Request(Url);
        assert.isTrue((await signer.create("Policy-A")!.sign(request)).isSuccess);

        assert.isTrue((await verifier.verify(request.clone())).isSuccess);

        vi.setSystemTime(start.getTime() + 4_995);
        latency = 10;
        const replay = await verifier.verify(request);

        assert.isFalse(replay.isSuccess);
        assert.equal(replay.reason, "replayed");
    } finally {
        vi.useRealTimers();
    }
});

test("HmacManager_Verify_Rejects_A_Signature_Dated_In_The_Future", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    request.headers.set(
        HmacAuthenticationDefaults.Headers.DateRequested,
        (Date.now() + 60_000).toString());

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "expired");
});

test.each([
    { skew: undefined, ahead: 1, accepted: false },
    { skew: 0, ahead: 1, accepted: false },
    { skew: 2, ahead: 2000, accepted: true },
    { skew: 2, ahead: 2001, accepted: false }
])("HmacManager_Verify_With_A_Clock_Skew_Of_$skew_s_And_A_Request_Dated_$ahead_ms_Ahead", async ({ skew, ahead, accepted }) => {
    const start = new Date("2026-01-01T00:00:00Z").getTime();
    vi.useFakeTimers({ toFake: ["Date"] });

    try {
        const { signer, verifier } = createPair(createPolicy({ maxAgeInSeconds: 5, clockSkewInSeconds: skew }));
        const request = new Request(Url);
        vi.setSystemTime(start + ahead);
        await signer.create("Policy-A")!.sign(request);

        vi.setSystemTime(start);
        const result = await verifier.verify(request.clone());
        assert.equal(result.isSuccess, accepted);
        assert.equal(result.reason, accepted ? undefined : "expired");

        if (accepted) {
            // The nonce is held until the request's own date plus the max age.
            vi.setSystemTime(start + ahead + 4999);
            assert.equal((await verifier.verify(request.clone())).reason, "replayed");
            vi.setSystemTime(start + ahead + 5000);
            assert.equal((await verifier.verify(request.clone())).reason, "expired");
        }
    } finally {
        vi.useRealTimers();
    }
});

test.each([-1, NaN, Infinity])("HmacManagerFactory_Rejects_A_Clock_Skew_Of_%s", clockSkewInSeconds => {
    assert.throws(() => new HmacManagerFactory([createPolicy({ clockSkewInSeconds })]), RangeError);
});

test("HmacManager_Verify_Rejects_A_Replayed_Request", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);

    const first = await verifier.verify(request);
    const second = await verifier.verify(request);

    assert.isTrue(first.isSuccess);
    assert.isFalse(second.isSuccess);
    assert.equal(second.reason, "replayed");
});

test("HmacManager_Verify_Rejects_A_Forged_Signature_Without_Spending_The_Nonce", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);

    const forged = new Request(Url, { headers: request.headers });
    forged.headers.set(HmacAuthenticationDefaults.Headers.Authorization, "Hmac Zm9yZ2Vk");

    const forgedResult = await verifier.verify(forged);
    const genuineResult = await verifier.verify(request);

    assert.isFalse(forgedResult.isSuccess);
    assert.equal(forgedResult.reason, "signature-mismatch");
    assert.isTrue(genuineResult.isSuccess);
});

test("HmacManager_Verify_Accepts_Only_One_Of_Concurrent_Replays", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);

    const results = await Promise.all(
        Array.from({ length: 32 }, () => verifier.verify(new Request(Url, { headers: request.headers }))));

    assert.equal(results.filter(result => result.isSuccess).length, 1);
});

test("HmacManager_Verify_Rejects_An_Unregistered_Policy", async () => {
    const signer = new HmacManagerFactory([createPolicy()]);
    const verifier = new HmacManagerFactory([createPolicy({ name: "Policy-B" })]);

    const request = new Request(Url);
    await signer.create("Policy-A")!.sign(request);

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "policy-not-found");
});

test("HmacManager_Verify_Rejects_A_Request_Naming_A_Scheme_The_Policy_Does_Not_Declare", async () => {
    const { signer, verifier } = createPair(createPolicy({
        schemes: [{ name: "Scheme-A", headers: ["X-Tenant-Id"] }]
    }));

    const request = new Request(Url, { headers: { "X-Tenant-Id": "acme" } });
    await signer.create("Policy-A", "Scheme-A")!.sign(request);
    request.headers.set(HmacAuthenticationDefaults.Headers.Scheme, "Scheme-Z");

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "policy-not-found");
});

test("HmacManager_Verify_Accepts_A_Request_Signed_With_A_Scheme", async () => {
    const { signer, verifier } = createPair(createPolicy({
        schemes: [{ name: "Scheme-A", headers: ["X-Tenant-Id", "X-User-Id"] }]
    }));

    const request = new Request(Url, {
        headers: { "X-Tenant-Id": "acme", "X-User-Id": "42" }
    });

    await signer.create("Policy-A", "Scheme-A")!.sign(request);
    const result = await verifier.verify(request);

    assert.isTrue(result.isSuccess);
    assert.equal(result.hmac?.scheme, "Scheme-A");

    // The values the signature covered, which is what makes them usable as claims.
    assert.deepEqual(result.headerValues, { "X-Tenant-Id": "acme", "X-User-Id": "42" });
});

test("HmacManager_Verify_Rejects_A_Tampered_Scheme_Header_Value", async () => {
    const { signer, verifier } = createPair(createPolicy({
        schemes: [{ name: "Scheme-A", headers: ["X-Tenant-Id"] }]
    }));

    const request = new Request(Url, { headers: { "X-Tenant-Id": "acme" } });
    await signer.create("Policy-A", "Scheme-A")!.sign(request);

    // The point of a scheme: these values are inside the signature, so changing one in
    // transit invalidates it rather than quietly becoming the verifier's truth.
    request.headers.set("X-Tenant-Id", "evilcorp");

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "signature-mismatch");
});

test("HmacManager_Verify_Rejects_A_Request_Missing_A_Header_Its_Scheme_Requires", async () => {
    const { signer, verifier } = createPair(createPolicy({
        schemes: [{ name: "Scheme-A", headers: ["X-Tenant-Id"] }]
    }));

    const request = new Request(Url, { headers: { "X-Tenant-Id": "acme" } });
    await signer.create("Policy-A", "Scheme-A")!.sign(request);
    request.headers.delete("X-Tenant-Id");

    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "headers-missing");
});

test("HmacManager_Verify_Accepts_A_Request_Signed_With_Consolidated_Headers", async () => {
    const { signer, verifier } = createPair(createPolicy(), true);
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    assert.isNotNull(request.headers.get(HmacAuthenticationDefaults.Headers.Options));

    const result = await verifier.verify(request);

    assert.isTrue(result.isSuccess);
});

test("HmacManager_Verify_Rejects_Consolidated_Headers_When_Not_Configured_For_Them", async () => {
    const signer = new HmacManagerFactory([createPolicy()], true);
    const verifier = new HmacManagerFactory([createPolicy()], false);

    const request = new Request(Url);
    await signer.create("Policy-A")!.sign(request);

    // The two ends disagreeing about header layout is a misconfiguration, and this is
    // what it looks like: the verifier is reading headers the signer never sent.
    const result = await verifier.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "headers-missing");
});

test("HmacManager_Verify_Does_Not_Report_The_Callers_Signature_As_Verified", async () => {
    const { signer, verifier } = createPair();
    const request = new Request(Url);

    await signer.create("Policy-A")!.sign(request);
    const result = await verifier.verify(tamper(request, "https://localhost:7216/api/admin"));

    // A failure must not hand back an hmac at all — anything downstream reading
    // result.hmac without checking isSuccess would be reading the attacker's claims.
    assert.isNull(result.hmac);
});

test("HmacManager_Verify_On_A_Manager_Rejects_A_Request_For_Another_Policy", async () => {
    // Two policies sharing a key pair. The policy name is not part of the signing
    // content, so without the explicit check a manager for one would happily verify a
    // request signed for the other.
    const signer = new HmacManagerFactory([createPolicy({ name: "Policy-A" })]);
    const verifier = new HmacManagerFactory([
        createPolicy({ name: "Policy-A" }),
        createPolicy({ name: "Policy-B" })
    ]);

    const request = new Request(Url);
    await signer.create("Policy-A")!.sign(request);

    const result = await verifier.create("Policy-B")!.verify(request);

    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "policy-not-found");
});
