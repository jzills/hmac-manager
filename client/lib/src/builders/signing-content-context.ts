type SigningContentContext = {
    request: Request | null; 
    publicKey: string; 
    dateRequested: Date; 
    nonce: string;
    /** The name of the policy the request is signed under. */
    policy: string;
    /** The name of the scheme the request is signed under, or null if there is none. */
    scheme: string | null;
    /** The names of the headers the scheme covers, in the order of `signedHeaders`. */
    signedHeaderNames: string[];
    /** The values of the headers the scheme covers. */
    signedHeaders: string[];
    contentHash: string | null; 
}


export default SigningContentContext;