import { SigningFormat } from "../utilities/signing-format";

/**
 * Represents the HMAC data used for signing requests.
 */
type Hmac = {
    /** 
     * The policy used for generating the HMAC.
     */
    policy: string;

    /** 
     * The scheme used for generating the HMAC, or null if not applicable.
     */
    scheme: string | null;

    /** The date and time when the request was created. */
    dateRequested: Date;
    
    /** A unique string for each request to prevent replay attacks. */
    nonce: string;
    
    /** The content to be signed, typically a hash of the request body. */
    signingContent: string;
    
    /** The list of headers included in the signature, or null if none. */
    signedHeaders: string[] | null;
    
    /** The generated HMAC signature, as it is sent: in format 2 it starts with `2.`. */
    signature: string;

    /**
     * The layout of the signing content. Absent when the policy builds its own with a
     * `signingContentAccessor`. A verifier can count the requests still in format 1.
     */
    signingFormat?: SigningFormat;
}

export default Hmac;