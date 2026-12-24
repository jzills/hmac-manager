import { createUnusableRequest } from "./unusable-requests";
import { isFaithfulTarget } from "../utilities/request-target";

/**
 * The parts of a Node `IncomingMessage` this adapter reads.
 *
 * Described structurally rather than imported from `node:http` so that neither this
 * package nor anything consuming it needs `@types/node`. An `IncomingMessage` satisfies
 * it as-is; so does Express's `Request`, which extends it. The alternative — importing
 * the real type — would put `node:http` in the published declarations and break the
 * typecheck of every browser-only consumer, to describe four properties.
 */
export type NodeRequestLike = {
    /** The request target, path and query. */
    url?: string;

    /**
     * The request target as it was received, which Express keeps here. Inside middleware mounted
     * at a path, `url` lacks that path. Used instead of `url` where it is present.
     */
    originalUrl?: string;

    /** The HTTP method. */
    method?: string;

    /** The request headers, lowercased by Node, with repeated ones as arrays. */
    headers: Record<string, string | string[] | undefined>;

    /**
     * The underlying socket, inspected only for whether TLS terminated here.
     *
     * Typed loosely on purpose: naming the one property that matters would make this a
     * weak type, which a real `Socket` — having every property except that one — is not
     * assignable to.
     */
    socket?: unknown;

    /** The HTTP/2 stream, inspected only for whether a body follows the headers. */
    stream?: unknown;
};

/**
 * How to turn a Node request into the Fetch `Request` that `verify` expects.
 */
export type FromNodeRequestOptions = {
    /**
     * The raw request body, exactly as it arrived on the wire.
     *
     * Required for any request that has one. Node does not buffer the body, and a body
     * parser that has already consumed it leaves only its parsed form behind — and
     * `JSON.stringify` of that is not byte-identical to what the caller signed. Key
     * order, whitespace and number formatting are all free to differ, so the content
     * hash differs, so the signature does not match, and the failure looks exactly like
     * a forged request.
     *
     * With Express, capture it during parsing:
     *
     * ```ts
     * app.use(express.json({
     *     verify: (req, _res, buf) => { (req as any).rawBody = buf; }
     * }));
     * ```
     */
    body?: Uint8Array | string;

    /**
     * The origin the caller addressed, as `https://host:port`.
     *
     * Overrides everything below. Use it where the request cannot say for itself — a
     * Unix socket, or a proxy that rewrites the Host header.
     */
    baseUrl?: string;

    /**
     * Whether to believe `x-forwarded-proto` and `x-forwarded-host`.
     *
     * Off by default, and that default is the security-relevant one: those headers are
     * ordinary request headers, so anything that can reach this process directly can set
     * them. They are only trustworthy where a proxy is guaranteed to overwrite them,
     * which the process itself cannot verify — hence an explicit opt-in.
     *
     * Turn it on when running behind an ingress or load balancer that terminates TLS,
     * because otherwise the scheme seen here is `http` while the caller signed `https`.
     */
    trustProxy?: boolean;
};

/**
 * Builds a Fetch `Request` from a Node `IncomingMessage`, so requests arriving through
 * `node:http`, Express, Koa or Fastify can be verified.
 *
 * Runtimes with a native `Request` — Hono, Next.js route handlers, Deno, Bun,
 * Cloudflare Workers — already have one and do not need this.
 *
 * Reconstructing the URL is the delicate part, and the reason this exists rather than
 * being left to each caller. The signing content covers the host, path and query, so a
 * URL rebuilt even slightly differently from the one the caller signed produces a
 * signature mismatch — reported identically to a forgery, and with nothing in the
 * request to suggest the verifier was the one that got it wrong.
 *
 * Never throws for anything the caller of the server controls. A request that cannot be
 * verified — a method `Request` refuses, a target or `Host` that does not form a URL, a
 * target that `URL` would resolve to a different path, an absolute target that names another
 * host, a body on a GET or HEAD — comes back as a stand-in that `verify` rejects with
 * `request-malformed`, because an exception here would escape `verify`'s own handling and
 * could end the process. A `baseUrl` that is not a URL does throw: that is the server's
 * own configuration.
 *
 * @param request - The incoming Node request.
 * @param options - Body and origin handling. See {@link FromNodeRequestOptions}.
 * @returns A `Request` carrying the same method, URL, headers and body.
 */
export const fromNodeRequest = (
    request: NodeRequestLike,
    options: FromNodeRequestOptions = {}
): Request => {
    const baseOrigin = options.baseUrl === undefined ? undefined : new URL(options.baseUrl).origin;

    try {
        return toRequest(request, options, baseOrigin);
    } catch (error: unknown) {
        return createUnusableRequest(error instanceof Error ? error : new Error(String(error)));
    }
};

const toRequest = (
    request: NodeRequestLike,
    options: FromNodeRequestOptions,
    baseOrigin: string | undefined
): Request => {
    const origin = baseOrigin ?? new URL(getOrigin(request, options)).origin;
    const target = getPathAndQuery(request.originalUrl ?? request.url ?? "/", origin);
    if (!isFaithfulTarget(target)) {
        throw new Error("The request target is not one a client sends, so it cannot be verified.");
    }

    const url = new URL(`${origin}${target}`);
    const method = request.method ?? "GET";

    const headers = new Headers();
    for (const [name, value] of Object.entries(request.headers)) {
        // HTTP/2 lists the request line among the headers, as `:method`, `:path` and so on.
        if (value === undefined || name.startsWith(":")) {
            continue;
        }

        // A repeated header arrives as an array. Appended one by one rather than joined,
        // so the Headers instance does its own comma-folding and a value that itself
        // contains a comma is not silently turned into two.
        for (const single of Array.isArray(value) ? value : [value]) {
            headers.append(name, single);
        }
    }

    // A Request may not carry a body on GET or HEAD, so the signature cannot be checked
    // against one. Dropping it would verify the request without it, and leave the
    // application holding a body nothing vouched for.
    const hasBody = getHasBody(request, options);
    if (hasBody && (method === "GET" || method === "HEAD")) {
        throw new Error(`A ${method} request with a body cannot be verified.`);
    }

    const result = new Request(url, {
        method,
        headers,
        ...(hasBody ? { body: toBodyInit(options.body!) } : {})
    });

    // `Request` turns `delete` into `DELETE`, but the application is given the one that was sent.
    if (result.method !== method) {
        throw new Error("The request's method is not written in uppercase, so it cannot be verified.");
    }

    return result;
};

/**
 * Whether there is a body to verify, having checked that what was passed can be the one sent.
 *
 * A body that was left out or passed in its parsed form would otherwise read as no body at
 * all. If the caller signed none, the request would verify, and the application would go on
 * to use a body nothing vouched for.
 */
const getHasBody = (request: NodeRequestLike, { body }: FromNodeRequestOptions): boolean => {
    const isRaw = typeof body === "string" || (ArrayBuffer.isView(body) && "length" in body);

    // The body parsers of Express 4 leave an empty object where there was no body.
    const isAbsent = body == null || (!isRaw && isEmptyObject(body));
    if (!isRaw && !isAbsent) {
        throw new Error("Pass the raw bytes of the body to fromNodeRequest, not a parsed one.");
    }

    // A body of unknown length can turn out to be empty, but only its bytes can show that. HTTP/2
    // announces one through its stream, having no transfer-encoding.
    const length = request.headers["content-length"];
    const isUnknownLength = request.headers["transfer-encoding"] !== undefined || (length === undefined &&
        (request.stream as { endAfterHeaders?: boolean } | undefined)?.endAfterHeaders === false);

    const hasBody = isRaw && body!.length > 0;
    if ((Number(length ?? 0) > 0 && !hasBody) || (isUnknownLength && isAbsent)) {
        throw new Error("The request has a body. Pass its raw bytes to fromNodeRequest as `body`.");
    }

    return hasBody;
};

const isEmptyObject = (value: object): boolean => {
    const prototype = Object.getPrototypeOf(value);
    return (prototype === Object.prototype || prototype === null) && Object.keys(value).length === 0;
};

/**
 * The path and query of a request target.
 *
 * Appended to the origin rather than resolved against it: a target of `//a/b` is a path
 * here, and is what the application routes on, but resolves as the host `a`.
 */
const getPathAndQuery = (target: string, origin: string): string => {
    if (target.startsWith("/")) {
        return target;
    }

    // The absolute form, `GET http://host/path`, which a server must accept. Only what follows
    // the origin is taken, so the origin has one source whichever form arrived. The host has to
    // be the same one, because the application can read this one from the request's `url`.
    // One with no host at all is refused, because `URL` takes the first path segment for it.
    const absolute = /^https?:\/\/([^/?#\\]+)(.*)$/i.exec(target);
    if (absolute === null) {
        throw new Error("The request target is neither a path nor an http or https URL.");
    }

    if (!isPlainHost(absolute[1]) || new URL(target).host !== new URL(origin).host) {
        throw new Error("The request target names a host other than the one the request was sent to.");
    }

    return absolute[2].startsWith("/") ? absolute[2] : `/${absolute[2]}`;
};

/**
 * Presents a body as something `Request` will accept.
 *
 * Bytes are copied into a fresh array rather than passed through. A `Buffer` — which is
 * what a Node body parser hands back — is backed by a pooled, possibly shared buffer,
 * and `BodyInit` admits only `ArrayBuffer`-backed views. The copy also detaches the body
 * from Node's pool, so a later write into that pool cannot alter what was hashed.
 */
const toBodyInit = (body: Uint8Array | string): BodyInit =>
    typeof body === "string" ? body : new Uint8Array(body);

/**
 * Works out the origin the caller addressed.
 */
const getOrigin = (request: NodeRequestLike, options: FromNodeRequestOptions): string => {
    /**
     * Reads a header, taking the first value where there are several.
     *
     * A chain of proxies appends to the `x-forwarded-*` headers, and the client-facing
     * proxy — the one that saw the origin the caller actually signed — is at the front.
     * The same applies whether the chain arrived as a comma-joined string or as repeated
     * headers, so both are unwrapped here.
     *
     * Matched case-insensitively. Node lowercases incoming header names, so this only
     * matters for something else shaped like an IncomingMessage, where getting it wrong
     * would surface as "no Host header" on a request that plainly has one.
     */
    const header = (name: string, isList = false): string | undefined => {
        const entry = Object.entries(request.headers)
            .find(([key]) => key.toLowerCase() === name);

        const value = Array.isArray(entry?.[1]) ? entry?.[1][0] : entry?.[1];
        return isList ? value?.split(",")[0].trim() : value;
    };

    // `encrypted` is present on a TLSSocket and absent otherwise, which is the only
    // first-hand evidence this process has about the scheme. Optional throughout: a real
    // IncomingMessage always has a socket, but this accepts anything shaped like one.
    const isEncrypted = (request.socket as { encrypted?: boolean } | undefined)?.encrypted === true;

    const protocol = (options.trustProxy === true ? header("x-forwarded-proto", true) : undefined) ??
        (isEncrypted ? "https" : "http");

    const forwardedHost = options.trustProxy === true ? header("x-forwarded-host", true) : undefined;

    // HTTP/2 names the host in `:authority`, and may carry a Host header as well. The application
    // can read either one, so they have to agree.
    const authority = header(":authority");
    const hostHeader = header("host");
    if (forwardedHost === undefined && authority !== undefined && hostHeader !== undefined &&
        withoutDefaultPort(authority, protocol) !== withoutDefaultPort(hostHeader, protocol)) {
        throw new Error("The request's :authority and Host header name different hosts.");
    }

    const host = forwardedHost ?? authority ?? hostHeader;

    if (host === undefined || host.length === 0) {
        throw new Error(
            "Cannot determine the request origin: no Host header. Pass baseUrl to fromNodeRequest.");
    }

    // `URL` would read past these, or map or decode them, to a host other than the one in the header,
    // which is the one the application sees.
    if (!/^https?$/i.test(protocol) || !isPlainHost(host)) {
        throw new Error("Cannot determine the request origin: the Host header does not hold a host.");
    }

    return `${protocol}://${host}`;
};

const isPlainHost = (host: string): boolean => !/[^\x21-\x7e]|[/\\?#@%,]/.test(host);

const withoutDefaultPort = (host: string, protocol: string): string =>
    host.toLowerCase().replace(protocol.toLowerCase() === "https" ? /:443$/ : /:80$/, "");

export default fromNodeRequest;
