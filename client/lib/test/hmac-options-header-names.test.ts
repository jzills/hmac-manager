import { assert, test } from "vitest";
import HmacManagerFactory from "../src/hmac-manager-factory";
import HashAlgorithm from "../src/hash-algorithm";
import { escapeOption, fromBase64Utf8, toBase64Utf8, unescapeOption } from "../src/utilities/options-encoding";

// The same pairs are in test/HmacManager.Tests/Components/HmacHeaderParser/Test_HmacOptionsHeader_Names.cs,
// which is what keeps the two implementations able to read each other's header.
const names: [name: string, options: string][] = [
    ["Plain", "SG1hYy1Qb2xpY3k9UGxhaW4="],
    ["R&D", "SG1hYy1Qb2xpY3k9UiUyNkQ="],
    ["50%", "SG1hYy1Qb2xpY3k9NTAlMjU="],
    ["a%26b", "SG1hYy1Qb2xpY3k9YSUyNTI2Yg=="],
    ["a%2526b", "SG1hYy1Qb2xpY3k9YSUyNTI1MjZi"],
    ["Café", "SG1hYy1Qb2xpY3k9Q2Fmw6k="],
    ["日本 & co", "SG1hYy1Qb2xpY3k95pel5pysICUyNiBjbw=="],
];

test.each(names)("HmacOptionsHeader_Encodes_%s_As_DotNet_Does", (name, options) => {
    assert.equal(toBase64Utf8(`Hmac-Policy=${escapeOption(name)}`), options);
    assert.equal(unescapeOption(fromBase64Utf8(options).substring("Hmac-Policy=".length)), name);
});

test.each(names)("HmacOptionsHeader_Verifies_With_A_Policy_And_Scheme_Named_%s", async name => {
    const factory = new HmacManagerFactory([{
        name,
        publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
        privateKey: "zvg29s2cQ4idOqbUJWETOw==",
        contentHashAlgorithm: HashAlgorithm.SHA256,
        signatureHashAlgorithm: HashAlgorithm.SHA256,
        schemes: [{ name, headers: ["X-Account"] }]
    }], true);
    const request = new Request("https://localhost/api", { headers: { "X-Account": "1" } });
    assert.isTrue((await factory.create(name, name)!.sign(request)).isSuccess);

    const result = await factory.verify(request);
    assert.isTrue(result.isSuccess, result.reason);
    assert.equal(result.hmac?.policy, name);
    assert.equal(result.hmac?.scheme, name);
});

test.each(["50%", "100% more"])("HmacOptionsHeader_Reads_%s_From_An_Earlier_Version", name => {
    assert.equal(unescapeOption(name), name);
});
