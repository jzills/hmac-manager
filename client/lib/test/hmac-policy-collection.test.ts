import { assert, test } from "vitest";
import HmacManagerFactory from "../src/hmac-manager-factory";
import HmacPolicy from "../src/components/hmac-policy";
import HashAlgorithm from "../src/hash-algorithm";

const createPolicy = (name: string, schemes: HmacPolicy["schemes"] = []): HmacPolicy => ({
    name,
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: btoa("thisIsMySuperCoolPrivateKey"),
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes
});

test.each(["toString", "constructor", "__proto__", "hasOwnProperty"])(
    "HmacPolicyCollection_Does_Not_Find_A_Policy_Named_After_An_Inherited_Member: %s", async (name) => {
        const factory = new HmacManagerFactory([createPolicy("Policy")]);
        assert.isNull(factory.create(name));
        assert.isNull(factory.create("Policy", name));

        const request = new Request("https://localhost/api");
        await factory.create("Policy")!.sign(request);
        request.headers.set("Hmac-Policy", name);

        assert.equal((await factory.verify(request)).reason, "policy-not-found");
    });

test("HmacPolicyCollection_Finds_A_Policy_Named_After_An_Inherited_Member_That_Exists", () => {
    assert.isNotNull(new HmacManagerFactory([createPolicy("__proto__")]).create("__proto__"));
});

test("HmacPolicyCollection_Keeps_Names_With_Colons_Apart", async () => {
    const factory = new HmacManagerFactory([
        createPolicy("a", [{ name: "b:c", headers: ["X-1"] }]),
        createPolicy("a:b", [{ name: "c", headers: ["X-2"] }, { name: "null", headers: ["X-3"] }])
    ]);

    const request = new Request("https://localhost/api", { headers: { "X-1": "one" } });
    assert.deepEqual((await factory.create("a", "b:c")!.sign(request)).hmac?.signedHeaders, ["X-1"]);

    const unschemed = new Request("https://localhost/api");
    assert.isNull((await factory.create("a:b")!.sign(unschemed)).hmac?.scheme);
});

test("HmacManagerFactory_Refuses_A_Scheme_Of_A_Policy_That_Leaves_Schemes_Out", async () => {
    // Allowed by nothing but JavaScript, where a caller could otherwise make verify throw.
    const { schemes: _, ...policy } = createPolicy("Policy");
    const factory = new HmacManagerFactory([policy as HmacPolicy]);
    const request = new Request("https://localhost/api", {
        headers: { Authorization: "Hmac x", "Hmac-Policy": "Policy", "Hmac-Scheme": "Scheme" }
    });

    assert.equal((await factory.verify(request)).reason, "policy-not-found");
    assert.isTrue((await factory.create("Policy")!.sign(new Request("https://localhost/api"))).isSuccess);
});
