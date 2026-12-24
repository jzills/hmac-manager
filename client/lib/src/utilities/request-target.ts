const Unreserved = /[A-Za-z0-9\-._~]/;

const encode = (byte: number): string => `%${byte.toString(16).toUpperCase().padStart(2, "0")}`;

/**
 * Writes a path and query in the one spelling that format 2 signs, whichever URL parser it
 * came from. The .NET library has the same rules in `RequestTarget.cs`.
 *
 * An escape of an unreserved character is decoded, any other keeps its escape in uppercase,
 * and every character that is neither unreserved nor one of `/?:@!$&()*+,;=` is encoded. An
 * empty query is dropped along with its `?`.
 */
export const normalizeRequestTarget = (pathAndQuery: string): string => {
    const target = pathAndQuery.indexOf("?") === pathAndQuery.length - 1
        ? pathAndQuery.slice(0, -1)
        : pathAndQuery;

    return target.replace(/%([0-9A-Fa-f]{2})|[^A-Za-z0-9\-._~/?:@!$&()*+,;=]/gu, (match, hex?: string) => {
        if (hex === undefined) {
            return Array.from(new TextEncoder().encode(match), encode).join("");
        }

        const byte = parseInt(hex, 16);
        const character = String.fromCharCode(byte);
        return Unreserved.test(character) ? character : encode(byte);
    });
};

/**
 * Whether a target received by a server still names the same resource once `URL` has parsed it.
 *
 * `URL` resolves dot segments, turns a backslash into a slash, drops control characters and
 * cuts a fragment off, while Node hands the application the target as it was sent. Each of
 * those would verify a request against a path other than the one it is routed on. No client
 * sends them, because it resolves them the same way before it signs.
 */
export const isFaithfulTarget = (target: string): boolean => {
    const path = target.split("?", 1)[0];

    return !/[\u0000-\u0020\u007f#]/.test(target) &&
        !path.includes("\\") &&
        !path.replace(/%2e/gi, ".").split("/").some(segment => segment === "." || segment === "..");
};
