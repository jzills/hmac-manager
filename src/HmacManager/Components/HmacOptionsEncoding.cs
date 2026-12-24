using System.Text.RegularExpressions;

namespace HmacManager.Components;

/// <summary>
/// Escapes a value for the <c>Hmac-Options</c> header, whose fields are separated by <c>&amp;</c>.
/// </summary>
/// <remarks>
/// Only the separator and the escape character itself are escaped, so any other value is written
/// exactly as earlier versions wrote it, and a value those versions wrote reads back unchanged
/// unless it contains a literal <c>%25</c> or <c>%26</c>. The TypeScript client does the same.
/// </remarks>
internal static partial class HmacOptionsEncoding
{
    [GeneratedRegex("%2[56]")]
    private static partial Regex Escaped();

    internal static string Escape(string value) =>
        value.Replace("%", "%25").Replace("&", "%26");

    // One pass, so that an escaped "%26" does not become a separator.
    internal static string Unescape(string value) =>
        Escaped().Replace(value, match => match.Value == "%25" ? "%" : "&");
}
