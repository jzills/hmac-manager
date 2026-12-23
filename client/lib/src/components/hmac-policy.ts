import SigningContentAccessor from "../builders/signing-content-accessor";
import HashAlgorithm from "../hash-algorithm";
import { SigningFormat } from "../utilities/signing-format";
import HmacScheme from "./hmac-scheme";

/**
 * Represents an HMAC policy configuration.
 */
type HmacPolicy = {
    /** The name of the HMAC policy. */
    name: string;

    /** The public key used for HMAC signing. */
    publicKey: string;

    /** The private key used for HMAC signing. */
    privateKey: string;

    /** The algorithm used to compute the content hash. */
    contentHashAlgorithm: HashAlgorithm;

    /** The algorithm used to compute the signature hash. */
    signatureHashAlgorithm: HashAlgorithm;

    /** The schemes associated with this HMAC policy. */
    schemes: HmacScheme[];

    /**
     * How long a signature made under this policy stays valid, in seconds.
     *
     * Used when verifying: a request whose `Hmac-DateRequested` is older than this is
     * rejected. Signing ignores it.
     *
     * Defaults to 30, matching `Nonce.MaxAgeInSeconds` on the .NET side — the two ends
     * do not have to agree, but the shorter of them is what decides, so a verifier
     * configured tighter than its signers rejects requests that were never late.
     */
    maxAgeInSeconds?: number;

    /**
     * How far ahead of this host's clock a request may be dated, in seconds, for signers
     * whose clocks run fast.
     *
     * Used when verifying; signing ignores it. It does not extend `maxAgeInSeconds`.
     *
     * Defaults to 0, which rejects any request dated in the future, matching
     * `ClockSkewInSeconds` on the .NET side. A negative or non-finite value throws a
     * `RangeError` when the policy is loaded.
     */
    clockSkewInSeconds?: number;

    /**
     * The signing format requests are signed in. Set it to 1 for a verifier older than
     * v3.0.0, which does not know format 2. Verifying ignores it.
     *
     * Defaults to 2. It has no effect with a `signingContentAccessor`.
     */
    signingFormat?: SigningFormat;

    /**
     * The oldest signing format accepted when verifying. Set it to 2 once every signer
     * uses format 2. Signing ignores it.
     *
     * Defaults to 1. It has no effect with a `signingContentAccessor`.
     */
    minimumSigningFormat?: SigningFormat;

    signingContentAccessor?: SigningContentAccessor;
};

export default HmacPolicy;