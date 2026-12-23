import HmacPolicy from "./hmac-policy";
import HmacScheme from "./hmac-scheme";
import { getClockSkewInSeconds } from "../utilities/clock-skew";
import { getSigningFormats } from "../utilities/signing-format";

/**
 * Represents a collection of HMAC policies and their associated schemes.
 */
export default class HmacPolicyCollection {
    /**
     * The policies by name. A map and not a plain object, whose inherited members a request
     * could name: `Hmac-Policy: toString` would resolve to a function.
     */
    private readonly policies = new Map<string, HmacPolicy>();

    /**
     * Creates an instance of HmacPolicyCollection.
     * 
     * @param policies - An array of HMAC policies to be added to the collection.
     */
    constructor(policies: HmacPolicy[]) {
        for (const policy of policies) {
            // Checked here so that bad values fail at startup, not on the first request.
            getClockSkewInSeconds(policy);
            getSigningFormats(policy);
            this.policies.set(policy.name, policy);
        }
    }

    /**
     * Retrieves a matching HMAC policy and scheme based on the provided names.
     * 
     * @param policy - The name of the HMAC policy to retrieve.
     * @param scheme - The name of the HMAC scheme to retrieve (optional).
     * @returns A tuple containing the matching HMAC policy and scheme, or null if not found.
     */
    get(policy: string, scheme: string | null = null): [HmacPolicy | null, HmacScheme | null] {
        const matchingPolicy = this.policies.get(policy) ?? null;

        // The last of two with the same name, as for policies. JavaScript can leave `schemes` out.
        const matchingScheme = scheme === null ? null :
            matchingPolicy?.schemes?.findLast(({ name }) => name === scheme) ?? null;

        return [matchingPolicy, matchingScheme];
    }
}
