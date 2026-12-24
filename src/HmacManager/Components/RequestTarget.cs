using System.Text;
using System.Text.RegularExpressions;
using HmacManager.Exceptions;
using Microsoft.AspNetCore.Http;

namespace HmacManager.Components;

/// <summary>
/// The path and query of a request, as it is signed and as it is read back from a server.
/// </summary>
internal static class RequestTarget
{
    /// <summary>
    /// The characters left as they are in format 2, besides letters and digits. Every other one
    /// is percent-encoded.
    /// </summary>
    private const string Literal = "-._~/?:@!$&()*+,;=";

    /// <summary>
    /// Creates the URI a received request is verified against.
    /// </summary>
    /// <param name="scheme">The URI scheme.</param>
    /// <param name="host">The host, with its port if it has one.</param>
    /// <param name="target">The path and query, percent-encoded, as the application routes on them.</param>
    /// <exception cref="BadHeaderFormatException">
    /// Thrown if the parts do not form a URI, or form one that names a different resource.
    /// </exception>
    /// <remarks>
    /// <see cref="Uri"/> resolves dot segments, turns a backslash into a slash, trims whitespace and
    /// cuts a fragment off. Each of those would verify a request against a path other than the one
    /// it is routed on. No client sends them, because it resolves them the same way before it signs.
    /// A delimiter in the scheme or the host would likewise move where the path begins.
    /// </remarks>
    public static Uri CreateUri(string scheme, string? host, string target)
    {
        // A percent sign that starts no escape is text. Uri encodes it too, but then takes the two
        // characters after it as they are, even where they start an escape.
        var escaped = LiteralPercent.Replace(target, "%25");

        if (!IsHttp(scheme) || !IsHost(host) || !IsFaithful(target) ||
            !Uri.TryCreate($"{scheme}://{host}{escaped}", UriKind.Absolute, out var uri))
        {
            throw new BadHeaderFormatException("The request does not have a host and a path that can be verified.");
        }

        return uri;
    }

    /// <summary>
    /// The host a request names, in the form a URI takes.
    /// </summary>
    /// <exception cref="BadHeaderFormatException">Thrown if the header does not hold a host.</exception>
    public static string GetHost(HttpRequest request)
    {
        try
        {
            return request.Host.ToUriComponent();
        }
        catch (ArgumentException)
        {
            // An internationalized name that does not decode, such as "xn--".
            throw new BadHeaderFormatException("The request does not have a host that can be verified.");
        }
    }

    /// <summary>
    /// Writes a path and query in the one spelling that format 2 signs, whichever URI parser it
    /// came from. The TypeScript client has the same rules in <c>request-target.ts</c>.
    /// </summary>
    public static string Normalize(string pathAndQuery)
    {
        var builder = new StringBuilder(pathAndQuery.Length);
        for (var i = 0; i < pathAndQuery.Length; i++)
        {
            var character = pathAndQuery[i];
            if (character == '%' && i + 2 < pathAndQuery.Length &&
                char.IsAsciiHexDigit(pathAndQuery[i + 1]) && char.IsAsciiHexDigit(pathAndQuery[i + 2]))
            {
                var value = Convert.ToByte(pathAndQuery.Substring(i + 1, 2), 16);
                if (IsUnreserved((char)value))
                {
                    builder.Append((char)value);
                }
                else
                {
                    AppendEncoded(builder, value);
                }

                i += 2;
            }
            else if (char.IsAsciiLetterOrDigit(character) || Literal.Contains(character))
            {
                builder.Append(character);
            }
            else
            {
                foreach (var value in Encoding.UTF8.GetBytes([character]))
                {
                    AppendEncoded(builder, value);
                }
            }
        }

        // An empty query, which some parsers keep the delimiter of and others drop.
        if (pathAndQuery.IndexOf('?') == pathAndQuery.Length - 1 && pathAndQuery.Length > 0)
        {
            builder.Length--;
        }

        return builder.ToString();
    }

    private static bool IsUnreserved(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '~';

    private static void AppendEncoded(StringBuilder builder, byte value) =>
        builder.Append('%').Append(value.ToString("X2"));

    private static readonly Regex LiteralPercent = new("%(?![0-9A-Fa-f]{2})", RegexOptions.CultureInvariant);

    private static bool IsHttp(string scheme) =>
        scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
        scheme.Equals("https", StringComparison.OrdinalIgnoreCase);

    private static bool IsHost(string? host) =>
        !string.IsNullOrEmpty(host) && host.IndexOfAny(['/', '\\', '?', '#', '@']) < 0 && !HasWhitespace(host);

    private static bool HasWhitespace(string value) =>
        value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));

    private static bool IsFaithful(string target)
    {
        if (!target.StartsWith('/') || target.Contains('#') || HasWhitespace(target))
        {
            return false;
        }

        var path = target.Split('?', 2)[0];
        return !path.Contains('\\') && !path
            .Replace("%2e", ".", StringComparison.OrdinalIgnoreCase)
            .Split('/')
            .Any(segment => segment is "." or "..");
    }
}
