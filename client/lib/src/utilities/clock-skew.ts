import HmacPolicy from "../components/hmac-policy";

/**
 * Reads a policy's clock skew, which defaults to 0.
 * @throws RangeError if the value is negative or not a finite number.
 */
export const getClockSkewInSeconds = (policy: HmacPolicy): number => {
    const clockSkewInSeconds = policy.clockSkewInSeconds ?? 0;
    if (!Number.isFinite(clockSkewInSeconds) || clockSkewInSeconds < 0) {
        throw new RangeError(
            `The clockSkewInSeconds of policy "${policy.name}" must be a number of seconds that is 0 or more.`);
    }

    return clockSkewInSeconds;
};
