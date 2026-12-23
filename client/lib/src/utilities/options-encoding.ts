import { getByteArray, getUnicode, getUtf8ByteArray } from "./hmac-utilities";

/**
 * Escapes a value for the `Hmac-Options` header, whose fields are separated by `&`.
 *
 * Only the separator and the escape character itself are escaped, so any other value is
 * written exactly as earlier versions wrote it. The .NET library does the same.
 */
export const escapeOption = (value: string): string =>
    value.replace(/%/g, "%25").replace(/&/g, "%26");

/**
 * Reverses {@link escapeOption}, in one pass so that an escaped `%26` does not become a
 * separator.
 */
export const unescapeOption = (value: string): string =>
    value.replace(/%2[56]/g, match => match === "%25" ? "%" : "&");

/**
 * Encodes text as base64 over its UTF-8 bytes, as .NET does. `btoa` alone takes one byte
 * per character, and throws above U+00FF.
 */
export const toBase64Utf8 = (value: string): string =>
    btoa(getUnicode(getUtf8ByteArray(value).buffer));

/**
 * Reverses {@link toBase64Utf8}. Throws if the value is not base64.
 */
export const fromBase64Utf8 = (value: string): string =>
    new TextDecoder("utf-8", { ignoreBOM: true }).decode(getByteArray(atob(value)));
