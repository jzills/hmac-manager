// Compiled against the built package by `npm run build`, as an application on `nodenext`
// would be. A declaration that does not resolve makes every type `any`, which compiles, so
// each error expected here is what proves that the types are there.
import {
    HashAlgorithm,
    HmacManager,
    HmacManagerFactory,
    fromNodeRequest,
    type Hmac,
    type HmacHeaderBuilder,
    type HmacPolicy,
    type HmacVerificationOptions,
    type HmacVerificationResult,
    type SigningContentAccessor,
    type SigningContentContext
} from "hmac-manager";

const signingContentAccessor: SigningContentAccessor = async (context: SigningContentContext) => context.nonce;

export const policy: HmacPolicy = {
    name: "Policy",
    publicKey: "eb8e9dae-08bd-4883-80fe-1d9a103b30b5",
    privateKey: "zvg29s2cQ4idOqbUJWETOw==",
    contentHashAlgorithm: HashAlgorithm.SHA256,
    signatureHashAlgorithm: HashAlgorithm.SHA256,
    schemes: [],
    signingContentAccessor
};

// @ts-expect-error
export const badPolicy: HmacPolicy = { name: 1 };

// @ts-expect-error
export const badManager: number = new HmacManagerFactory([policy]).create("Policy");

// @ts-expect-error
export const badNonce: number = {} as Hmac["nonce"];

// @ts-expect-error
export const badBuilder: number = {} as ReturnType<HmacHeaderBuilder["build"]>;

// @ts-expect-error
export const badOptions: HmacVerificationOptions = { nonceStore: 1 };

export const verify = (): Promise<HmacVerificationResult> =>
    new HmacManager(policy).verify(fromNodeRequest({ url: "/", headers: { host: "localhost" } }));
