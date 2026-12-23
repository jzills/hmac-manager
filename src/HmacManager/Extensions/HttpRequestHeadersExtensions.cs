using System.Net.Http.Headers;
using HmacManager.Components;
using HmacManager.Headers;
using HmacManager.Mvc;
using HmacManager.Schemes;

namespace HmacManager.Extensions;

/// <summary>
/// Provides extension methods for <see cref="HttpRequestHeaders"/>.
/// </summary>
internal static class HttpRequestHeadersExtensions
{
    /// <summary>
    /// Adds the headers of a signature, in place of those of an earlier one. A request is signed
    /// again when a handler outside the signing one retries it.
    /// </summary>
    /// <param name="source">The <see cref="HttpRequestHeaders"/> to which the headers will be added.</param>
    /// <param name="headers">The collection of <see cref="HeaderValue"/> to be added to the headers.</param>
    internal static void ReplaceHmacHeaders(this HttpRequestHeaders source, IReadOnlyCollection<HeaderValue> headers)
    {
        // Another scheme's credentials are not ours to drop, so adding to them still throws.
        if (source.Authorization?.Scheme == HmacAuthenticationDefaults.AuthenticationScheme)
        {
            source.Authorization = null;
        }

        // All of them, whichever the new signature uses: one left behind would contradict it.
        source.Remove(HmacAuthenticationDefaults.Headers.Policy);
        source.Remove(HmacAuthenticationDefaults.Headers.Scheme);
        source.Remove(HmacAuthenticationDefaults.Headers.Nonce);
        source.Remove(HmacAuthenticationDefaults.Headers.DateRequested);
        source.Remove(HmacAuthenticationDefaults.Headers.Options);

        foreach (var header in headers)
        {
#pragma warning disable CS8604
            source.Add(header.Name, header.Value);
#pragma warning restore CS8604
        }
    }

    /// <summary>
    /// Tries to parse the headers based on the provided <see cref="Scheme"/>.
    /// </summary>
    /// <param name="headers">The <see cref="HttpRequestHeaders"/> to be parsed.</param>
    /// <param name="scheme">The <see cref="Scheme"/> used to define which headers to look for.</param>
    /// <param name="signingFormat">The signing format the values are read for.</param>
    /// <param name="headerValues">The parsed <see cref="IReadOnlyCollection{HeaderValue}"/> containing the header values, if successful.</param>
    /// <returns><c>true</c> if the headers were successfully parsed according to the scheme; otherwise, <c>false</c>.</returns>
    internal static bool TryParseHeaders(
        this HttpRequestHeaders headers,
        Scheme? scheme,
        int signingFormat,
        out IReadOnlyCollection<HeaderValue> headerValues
    )
    {
        if (scheme is null)
        {
            headerValues = new List<HeaderValue>().AsReadOnly();
            return true;
        }
        else
        {
            var schemeHeaders = scheme.Headers.GetAll();
            var schemeHeaderValues = new List<HeaderValue>(schemeHeaders.Count);
            foreach (var schemeHeader in schemeHeaders)
            {
                if (headers.TryGetSignedValue(schemeHeader.Name!, signingFormat, out var schemeHeaderValue))
                {
                    schemeHeaderValues.Add(new HeaderValue(
                        schemeHeader.Name!,
                        schemeHeader.ClaimType,
                        schemeHeaderValue
                    ));
                }
                else
                {
                    headerValues = new List<HeaderValue>().AsReadOnly();
                    return false;
                }
            }

            headerValues = schemeHeaderValues.AsReadOnly();
            return true;
        }
    }

    /// <summary>
    /// Reads the value of a header a scheme signs, trimmed so that it agrees with a Fetch
    /// <c>Headers</c> value, which is normalized on the way in per specification.
    /// </summary>
    /// <remarks>
    /// Format 1 signs only the first value of a header sent more than once. Format 2 signs all of
    /// them, as they are sent, so one added on the way is noticed. They are read without parsing,
    /// which would rewrite the value of a header .NET knows.
    /// </remarks>
    /// <summary>
    /// Copies the headers exactly as they are, to be read from without changing the originals.
    /// </summary>
    /// <remarks>
    /// Enumerating headers, or reading one that .NET has a type for, parses it and leaves it in
    /// .NET's own spelling: <c>text/html;q=0.8</c> becomes <c>text/html; q=0.8</c>. Format 2 signs
    /// the text as it was sent, so a request read that way would verify only once.
    /// </remarks>
    internal static HttpRequestHeaders Copy(this HttpRequestHeaders headers)
    {
        var copy = new HttpRequestMessage().Headers;
        foreach (var header in headers.NonValidated)
        {
            copy.TryAddWithoutValidation(header.Key, header.Value);
        }

        return copy;
    }

    private static bool TryGetSignedValue(
        this HttpRequestHeaders headers, string name, int signingFormat, out string? value)
    {
        value = null;

        if (signingFormat == SigningFormats.Version1)
        {
            if (headers.TryGetValues(name, out var values))
            {
                value = values.First().Trim();
            }
        }
        else if (headers.NonValidated.TryGetValues(name, out var values))
        {
            value = values.ToString().Trim(' ', '\t');
        }

        return value is not null;
    }
}
