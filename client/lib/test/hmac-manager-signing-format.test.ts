import { assert, test } from "vitest";
import HmacManagerFactory from "../src/hmac-manager-factory";
import HmacPolicy from "../src/components/hmac-policy";
import HashAlgorithm from "../src/hash-algorithm";

const Url = "https://api.example.com/api/orders";

const createPolicy = (overrides: Partial<HmacPolicy> = {}): HmacPolicy => ({
    name: "Policy",
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: "zvg29s2cQ4idOqbUJWETOw==",
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes: [{ name: "Scheme", headers: ["X-Account", "X-Role"] }],
    ...overrides
});

const sign = async (overrides: Partial<HmacPolicy> = {}, account = "acme:admin", role = "user") => {
    const policy = createPolicy(overrides);
    const request = new Request(Url, { headers: { "X-Account": account, "X-Role": role } });
    const result = await new HmacManagerFactory([policy]).create(policy.name, "Scheme")!.sign(request);
    assert.isTrue(result.isSuccess);
    return request;
};

const verify = (request: Request, overrides: Partial<HmacPolicy> = {}) =>
    new HmacManagerFactory([createPolicy(overrides)]).verify(request);

const setSignature = (request: Request, change: (signature: string) => string) =>
    request.headers.set("Authorization", `Hmac ${change(request.headers.get("Authorization")!.slice("Hmac ".length))}`);

test("SigningFormat_Defaults_To_2_And_Verifies", async () => {
    const request = await sign();

    const result = await verify(request);

    assert.match(request.headers.get("Authorization")!, /^Hmac 2\./);
    assert.isTrue(result.isSuccess);
    assert.equal(result.hmac!.signingFormat, 2);
});

test.each([
    { signingFormat: 1 as const, isAccepted: true },
    { signingFormat: 2 as const, isAccepted: false }
])("SigningFormat_$signingFormat_Moving_Text_Between_Headers", async ({ signingFormat, isAccepted }) => {
    const request = await sign({ signingFormat }, "acme:admin", "user");
    request.headers.set("X-Account", "acme");
    request.headers.set("X-Role", "admin:user");

    assert.equal((await verify(request)).isSuccess, isAccepted);
});

test("SigningFormat_Changing_The_Prefix_Is_A_Mismatch", async () => {
    const format2 = await sign();
    setSignature(format2, signature => signature.slice(2));
    const format1 = await sign({ signingFormat: 1 });
    setSignature(format1, signature => `2.${signature}`);

    assert.equal((await verify(format2)).reason, "signature-mismatch");
    assert.equal((await verify(format1)).reason, "signature-mismatch");
});

test("MinimumSigningFormat_Refuses_An_Older_Format", async () => {
    const minimum = { minimumSigningFormat: 2 as const };

    assert.equal((await verify(await sign({ signingFormat: 1 }), minimum)).reason, "signing-format-refused");
    assert.isTrue((await verify(await sign(), minimum)).isSuccess);
});

test("SigningFormat_Does_Not_Apply_To_Custom_Signing_Content", async () => {
    const custom: Partial<HmacPolicy> = {
        minimumSigningFormat: 2,
        signingContentAccessor: async ({ policy, scheme, nonce }) => `${policy}|${scheme}|${nonce}`
    };
    const request = await sign(custom);

    const result = await verify(request, custom);

    assert.notMatch(request.headers.get("Authorization")!, /^Hmac 2\./);
    assert.isTrue(result.isSuccess);
    assert.isUndefined(result.hmac!.signingFormat);
});

test("SigningFormat_Rejects_A_Line_Break_In_A_Name", async () => {
    const policy = createPolicy({ name: "Policy\nName" });

    const result = await new HmacManagerFactory([policy]).create(policy.name)!.sign(new Request(Url));

    assert.isFalse(result.isSuccess);
});

test.each([0, 3])("HmacManagerFactory_Rejects_A_Signing_Format_Of_%s", value => {
    const format = value as 1;

    assert.throws(() => new HmacManagerFactory([createPolicy({ signingFormat: format })]), RangeError);
    assert.throws(() => new HmacManagerFactory([createPolicy({ minimumSigningFormat: format })]), RangeError);
});
