using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using HmacManager.Components;
using HmacManager.Mvc.Extensions.Internal;

namespace HmacManager.Features;

/// <summary>
/// Implements the <see cref="IHttpRequestMessageFeature"/> interface, providing access to an <see cref="HttpRequestMessage"/> 
/// in the context of an HTTP request.
/// </summary>
internal class HttpRequestMessageFeature : IHttpRequestMessageFeature
{
    private readonly HttpContext _httpContext;
    private HttpRequestMessage? _httpRequestMessage;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpRequestMessageFeature"/> class.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> associated with the HTTP request.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="httpContext"/> is <c>null</c>.</exception>
    public HttpRequestMessageFeature(HttpContext httpContext)
    {
        if (httpContext == null)
        {
            throw new ArgumentNullException(nameof(httpContext));
        }

        _httpContext = httpContext;
    }

    /// <summary>
    /// Gets or sets the <see cref="HttpRequestMessage"/> associated with the HTTP context.
    /// </summary>
    /// <remarks>
    /// If the <see cref="HttpRequestMessage"/> has not been created yet, it will be lazily created the first time this property is accessed.
    /// </remarks>
    public HttpRequestMessage HttpRequestMessage
    {
        get
        {
            if (_httpRequestMessage == null)
            {
                _httpRequestMessage = CreateHttpRequestMessage(_httpContext);
            }

            return _httpRequestMessage;
        }

        set => _httpRequestMessage = value;
    }

    /// <summary>
    /// Creates an <see cref="HttpRequestMessage"/> from the given <see cref="HttpContext"/>.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> to create the <see cref="HttpRequestMessage"/> from.</param>
    /// <returns>A new <see cref="HttpRequestMessage"/>.</returns>
    private static HttpRequestMessage CreateHttpRequestMessage(HttpContext httpContext)
    {
        var httpRequest = httpContext.Request;
        var uri = RequestTarget.CreateUri(
            httpRequest.Scheme,
            RequestTarget.GetHost(httpRequest),
            GetEncodedPath(httpContext) + httpRequest.QueryString);

        var message = new HttpRequestMessage(new HttpMethod(httpRequest.Method), uri);
        message.Options.TryAdd(nameof(HttpContext), httpContext);
        
        if (httpRequest.MayHaveContent())
        {
            message.Content = new StreamContent(httpRequest.Body);
        }

        foreach (var header in httpRequest.Headers)
        {
            if (!message.Headers.TryAddWithoutValidation(header.Key, (IEnumerable<string>)header.Value))
            {
                message.Content?.Headers.TryAddWithoutValidation(header.Key, (IEnumerable<string>)header.Value);
            }
        }

        return message;
    }

    /// <summary>
    /// The path the application routes on, percent-encoded as it was sent.
    /// </summary>
    /// <remarks>
    /// The server has decoded <see cref="HttpRequest.Path"/> once, except for an encoded slash. An
    /// escape still in it is therefore text, unless it is that slash, and passing it on as an escape
    /// would have it decoded a second time. The target as it was sent settles which it is, and is
    /// used only while it still decodes to the path being routed, which middleware can change.
    /// </remarks>
    internal static string GetEncodedPath(HttpContext httpContext)
    {
        var pathBase = httpContext.Request.PathBase;
        var path = pathBase.Value + httpContext.Request.Path.Value;
        var sent = httpContext.Features.Get<IHttpRequestFeature>()?.RawTarget?.Split('?', 2)[0];

        if (sent?.StartsWith('/') is true)
        {
            var decoded = PathString.FromUriComponent(sent).Value;
            if (decoded == path)
            {
                return sent;
            }

            // Middleware has restored a prefix that a proxy stripped from the target.
            if (decoded == httpContext.Request.Path.Value)
            {
                return Encode(pathBase.Value) + sent;
            }
        }

        var encoded = Encode(path);
        return encoded.Length > 0 ? encoded : "/";
    }

    private static string Encode(string? path) =>
        new PathString(EscapedPercent.Replace(path ?? string.Empty, "%25")).ToUriComponent();

    private static readonly Regex EscapedPercent = new("%(?!2F)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
