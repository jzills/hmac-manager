using HmacManager.Components;
using HmacManager.Diagnostics;
using HmacManager.Exceptions;
using HmacManager.Features;
using HmacManager.Kubernetes.Diagnostics;
using HmacManager.Mvc;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;

namespace HmacManager.Kubernetes;

internal class ExtAuthzHandler(
    IHmacAuthenticationContextProvider contextProvider,
    ILogger<ExtAuthzHandler> logger)
{
    public async Task<IResult> CheckAsync(HttpContext ctx)
    {
        // Envoy forwards the original request's method and path, so these are the caller's, not a
        // synthetic ext-authz route — they are what makes a denial identifiable in the mesh.
        var method = ctx.Request.Method;
        var path = ctx.Request.Path.ToString();

        // Envoy lowercases all custom headers. Normalize to case-insensitive before
        // passing to the context provider whose internal dictionary is case-sensitive.
        var headers = ctx.Request.Headers.ToDictionary(
            h => h.Key,
            h => h.Value.FirstOrDefault() ?? string.Empty,
            StringComparer.OrdinalIgnoreCase);

        try
        {
            if (!contextProvider.TryGetAuthenticationContext(headers, out var authContext))
            {
                // No HMAC Authorization header. The provider leaves this uncounted, since in an
                // application it may be an anonymous request for another scheme; here it is refused.
                HmacMetrics.VerificationRefused(HmacMetrics.VerificationOutcome.Unsigned);
                ServiceLog.RequestUnauthenticated(logger, method, path);
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (authContext.HmacManager is null)
            {
                // An undeclared scheme, already counted as unknown_scheme by the provider.
                ServiceLog.RequestUnauthenticated(logger, method, path);
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var scheme = ctx.Request.Headers["x-forwarded-proto"].FirstOrDefault() ?? ctx.Request.Scheme;

            // The target exactly as Envoy forwards it, not the decoded Path: the application behind
            // Envoy receives this, and may route two spellings of the same decoded path differently.
            // Kestrel always has it; an in-memory test server does not.
            var target = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (string.IsNullOrEmpty(target))
            {
                target = HttpRequestMessageFeature.GetEncodedPath(ctx) + ctx.Request.QueryString;
            }

            Uri uri;
            try
            {
                // Set by Envoy when allowPartialMessage let it cut the body short. The rest of the
                // body would reach the application with nothing vouching for it.
                if (ctx.Request.Headers["x-envoy-auth-partial-body"].Contains("true", StringComparer.OrdinalIgnoreCase))
                {
                    throw new BadHeaderFormatException("Only part of the request's body was sent to be verified.");
                }

                uri = RequestTarget.CreateUri(scheme, RequestTarget.GetHost(ctx.Request), target);
            }
            catch (BadHeaderFormatException)
            {
                // Nothing else counts it: the provider has already accepted the headers.
                HmacMetrics.VerificationRefused(HmacMetrics.VerificationOutcome.InvalidHeaders, authContext.Policy?.Name);
                throw;
            }

            var httpRequest = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), uri);

            if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
            {
                ctx.Request.EnableBuffering();

                // The buffering stream's Length is what it has buffered so far, so over an unread
                // body of unknown length a StreamContent reports 0 and the body is signed as absent.
                if (ctx.Request.ContentLength is null)
                {
                    await ctx.Request.Body.DrainAsync(ctx.RequestAborted);
                    ctx.Request.Body.Position = 0;
                }

                httpRequest.Content = new StreamContent(ctx.Request.Body);
            }

            foreach (var (key, values) in ctx.Request.Headers)
            {
                if (!httpRequest.Headers.TryAddWithoutValidation(key, (IEnumerable<string>)values))
                    httpRequest.Content?.Headers.TryAddWithoutValidation(key, (IEnumerable<string>)values);
            }

            var result = await authContext.HmacManager.VerifyAsync(httpRequest);

            if (!result.IsSuccess)
            {
                ServiceLog.RequestVerificationFailed(logger, method, path);
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            ServiceLog.RequestAllowed(logger, method, path, result.Hmac!.Policy, result.Hmac.Scheme);
            return Results.Ok();
        }
        catch (Exception e) when (e is HmacPolicyNotFoundException or MissingHeaderException or BadHeaderFormatException)
        {
            ServiceLog.RequestHeadersRejected(logger, method, path, e.Message);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }
}
