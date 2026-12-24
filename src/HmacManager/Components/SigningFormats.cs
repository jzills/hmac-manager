namespace HmacManager.Components;

/// <summary>
/// The layouts of the signing content, and how a signature says which one it was made over.
/// </summary>
/// <remarks>
/// A signature over format 2 is sent as <c>2.&lt;base64&gt;</c>. Base64 never contains a period, so a
/// signature without the prefix is always format 1, which predates it. The prefix only selects what
/// is recomputed: adding or removing it leaves a signature that matches nothing.
/// </remarks>
internal static class SigningFormats
{
    /// <summary>Values joined with colons, which does not show where one ends and the next begins.</summary>
    internal const int Version1 = 1;

    /// <summary>One labeled line per field. See <see cref="SigningContentBuilderVersion2"/>.</summary>
    internal const int Version2 = 2;

    /// <summary>The first line of format 2, which no format 1 content can start with.</summary>
    internal const string Version2Marker = "hmac-manager-2";

    private const string Version2Prefix = "2.";

    internal static bool IsSupported(int signingFormat) => signingFormat is Version1 or Version2;

    internal static int FromSignature(string? signature) =>
        signature?.StartsWith(Version2Prefix, StringComparison.Ordinal) ?? false ? Version2 : Version1;

    /// <summary>
    /// Labels a signature by the content it was computed over rather than by what was asked for, so
    /// one over an application's own signing content is never labeled as format 2.
    /// </summary>
    internal static string Label(string signature, string signingContent) =>
        signingContent.StartsWith($"{Version2Marker}\n", StringComparison.Ordinal)
            ? $"{Version2Prefix}{signature}"
            : signature;
}
