using HmacManager.Exceptions;

namespace HmacManager.Components;

/// <summary>
/// Builds signing content in format 2: one field per line, always the same fields in the same order,
/// with an empty line for one that does not apply. No field can contain a line break, so no two
/// requests share the same content.
/// </summary>
internal sealed class SigningContentBuilderVersion2 : SigningContentBuilder
{
    public override SigningContentBuilder CreateBuilder() => new SigningContentBuilderVersion2();

    public override string Build()
    {
        ArgumentNullException.ThrowIfNull(Context.Request, nameof(Context.Request));
        ArgumentNullException.ThrowIfNull(Context.PublicKey, nameof(Context.PublicKey));
        ArgumentNullException.ThrowIfNull(Context.DateRequested, nameof(Context.DateRequested));
        ArgumentNullException.ThrowIfNull(Context.Nonce, nameof(Context.Nonce));
        ArgumentNullException.ThrowIfNull(Context.Policy, nameof(Context.Policy));

        var requestUri = GetAbsoluteUri(Context.Request.RequestUri);

        Builder.Append(SigningFormats.Version2Marker);
        AppendLine(Context.Request.Method.Method);
        AppendLine(RequestTarget.Normalize(requestUri.PathAndQuery));
        AppendLine(GetAuthority(requestUri));
        AppendLine(Context.DateRequested.Value.ToUnixTimeMilliseconds().ToString());
        AppendLine(Context.Nonce.Value.ToString());
        AppendLine(Context.PublicKey.Value.ToString());
        AppendLine(Context.Policy);
        AppendLine(Context.Scheme);
        AppendLine(Context.ContentHash);

        foreach (var header in Context.HeaderValues)
        {
            AppendLine($"{header.Name?.ToLowerInvariant()}:{header.Value?.Trim(' ', '\t')}");
        }

        return Builder.ToString();
    }

    private void AppendLine(string? field)
    {
        if (field?.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            throw new BadHeaderFormatException("A value that is signed cannot contain a line break.");
        }

        Builder.Append('\n').Append(field);
    }
}
