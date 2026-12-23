import { assert, test } from "vitest";
import HmacManagerFactory from "../src/hmac-manager-factory";
import HashAlgorithm from "../src/hash-algorithm";

const createFactory = () => new HmacManagerFactory([{
    name: "MyPolicy",
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: btoa("thisIsMySuperCoolPrivateKey"),
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes: [{ name: "MyScheme", headers: ["X-Account"] }]
}]);

test("A request signed twice carries only the second signature", async () => {
    const factory = createFactory();
    const manager = factory.create("MyPolicy")!;
    const request = new Request("https://sample.com/api/orders", { method: "POST", body: "{}" });

    const first = await manager.sign(request);
    const second = await manager.sign(request);

    assert.isTrue(second.isSuccess);
    assert.equal(request.headers.get("Authorization"), `Hmac ${second.hmac!.signature}`);
    assert.notEqual(second.hmac!.nonce, first.hmac!.nonce);
    assert.isTrue((await manager.verify(request)).isSuccess);
});

test("Signing without a scheme after signing with one leaves no scheme behind", async () => {
    const factory = createFactory();
    const manager = factory.create("MyPolicy")!;
    const request = new Request("https://sample.com/api/orders", { headers: { "X-Account": "1" } });

    await factory.create("MyPolicy", "MyScheme")!.sign(request);
    await manager.sign(request);

    assert.isFalse(request.headers.has("Hmac-Scheme"));
    assert.isTrue((await manager.verify(request)).isSuccess);
});

test("Credentials of another scheme are not dropped", async () => {
    const request = new Request("https://sample.com/api/orders", { headers: { Authorization: "Bearer token" } });

    await createFactory().create("MyPolicy")!.sign(request);

    assert.include(request.headers.get("Authorization"), "Bearer token");
});
