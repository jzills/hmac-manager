import HmacPolicy from "../components/hmac-policy";

/**
 * A layout of the signing content. 1 joins values with colons; 2 gives each field a line
 * of its own, and says where every value ends.
 */
export type SigningFormat = 1 | 2;

/** The first line of format 2, which no format 1 content can start with. */
export const SigningFormat2Marker = "hmac-manager-2";

const SigningFormat2Prefix = "2.";

/**
 * Which format a signature was made over. A signature over format 2 is sent as
 * `2.<base64>`, and base64 never contains a period, so one without the prefix is format 1.
 * The prefix only selects what is recomputed: adding or removing it leaves a signature
 * that matches nothing.
 */
export const getSignatureFormat = (signature: string): SigningFormat =>
    signature.startsWith(SigningFormat2Prefix) ? 2 : 1;

/**
 * Labels a signature by the content it was computed over rather than by what was asked
 * for, so one over a policy's own signing content is never labeled as format 2.
 */
export const labelSignature = (signature: string, signingContent: string): string =>
    signingContent.startsWith(`${SigningFormat2Marker}\n`) ?
        `${SigningFormat2Prefix}${signature}` :
        signature;

/**
 * Reads the formats a policy signs in and accepts, which default to 2 and 1.
 * @throws RangeError if either is not 1 or 2.
 */
export const getSigningFormats = (policy: HmacPolicy): { signingFormat: SigningFormat, minimumSigningFormat: SigningFormat } => {
    const { signingFormat = 2, minimumSigningFormat = 1 } = policy;
    for (const [name, value] of Object.entries({ signingFormat, minimumSigningFormat })) {
        if (value !== 1 && value !== 2) {
            throw new RangeError(`The ${name} of policy "${policy.name}" must be 1 or 2.`);
        }
    }

    return { signingFormat, minimumSigningFormat };
};
