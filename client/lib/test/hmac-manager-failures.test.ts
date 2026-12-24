import { assert, test } from "vitest";
import HmacManager from "../src/hmac-manager";
import HmacManagerFactory from "../src/hmac-manager-factory";
import HmacPolicy from "../src/components/hmac-policy";
import HashAlgorithm from "../src/hash-algorithm";

const policy: HmacPolicy = {
    name: "Policy",
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: btoa("thisIsMySuperCoolPrivateKey"),
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes: [],
    clockSkewInSeconds: 5
};

test("HmacManager_Verify_Refuses_Rather_Than_Throws_When_The_Nonce_Store_Fails", async () => {
    const unreachable = new Error("ECONNREFUSED");
    const factory = new HmacManagerFactory([policy], false, {
        tryAdd: async () => { throw unreachable; }
    });

    const request = new Request("https://localhost/api");
    await factory.create("Policy")!.sign(request);

    const result = await factory.verify(request);
    assert.isFalse(result.isSuccess);
    assert.equal(result.reason, "verification-error");
    assert.equal(result.error, unreachable);
});

test("HmacManager_Sign_Fails_When_The_Private_Key_Is_Null", async () => {
    const result = await new HmacManager({ ...policy, privateKey: null as never }).sign(new Request("https://localhost/api"));

    assert.isFalse(result.isSuccess);
});

test("HmacManagerFactory_Verify_Refuses_Rather_Than_Throws_When_A_Policy_Is_Unusable", async () => {
    const factory = new HmacManagerFactory([{ ...policy, schemes: [null as never] }]);
    const result = await factory.verify(new Request("https://localhost/api", {
        headers: { "Hmac-Policy": "Policy", "Hmac-Scheme": "Scheme" }
    }));

    assert.equal(result.reason, "verification-error");
});

test("HmacManager_Sign_Fails_When_The_Request_Has_Credentials_Of_Another_Scheme", async () => {
    const request = new Request("https://localhost/api", { headers: { Authorization: "Bearer token" } });
    const result = await new HmacManager(policy).sign(request);

    assert.isFalse(result.isSuccess);
    assert.instanceOf(result.error, Error);
    assert.equal(request.headers.get("Authorization"), "Bearer token");
    assert.isNull(request.headers.get("Hmac-Policy"));
});

test.each(["", "  "])("HmacManager_Sign_Fails_When_The_Accessor_Returns_No_Content: '%s'", async (content) => {
    const manager = new HmacManager({ ...policy, signingContentAccessor: async () => content });
    const result = await manager.sign(new Request("https://localhost/api"));

    assert.isFalse(result.isSuccess);
});
