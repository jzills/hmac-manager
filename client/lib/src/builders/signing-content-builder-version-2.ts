import SigningContentBuilder from "./signing-content-builder";
import BadHeaderFormatError from "../exceptions/bad-header-format-error";
import { SigningFormat2Marker } from "../utilities/signing-format";
import { normalizeRequestTarget } from "../utilities/request-target";

/**
 * Builds signing content in format 2: one field per line, always the same fields in the
 * same order, with an empty line for one that does not apply. No field can contain a line
 * break, so no two requests share the same content.
 *
 * Mirrors `SigningContentBuilderVersion2` on the .NET side.
 */
export default class SigningContentBuilderVersion2 extends SigningContentBuilder {
    createBuilder = () => new SigningContentBuilderVersion2();

    build = async () => {
        const { method, url } = this.context.request as Request;
        const { host, search, pathname } = new URL(url);

        const lines = [
            SigningFormat2Marker,
            method,
            normalizeRequestTarget(`${pathname}${search}`),
            host,
            this.context.dateRequested.getTime().toString(),
            this.context.nonce,
            this.context.publicKey,
            this.context.policy,
            this.context.scheme ?? "",
            this.context.contentHash ?? "",
            ...this.context.signedHeaders.map((value, index) =>
                `${this.context.signedHeaderNames[index].toLowerCase()}:${value}`)
        ];

        if (lines.some(line => /[\r\n]/.test(line))) {
            throw new BadHeaderFormatError("A value that is signed cannot contain a line break.");
        }

        return lines.join("\n");
    }
}
