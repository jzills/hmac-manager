using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using HmacManager.Caching;
using HmacManager.Diagnostics;
using HmacManager.Exceptions;
using HmacManager.Extensions;

namespace HmacManager.Components;

/// <summary>
/// A class representing a <see cref="HmacManager"/>.
/// </summary>
public class HmacManager : IHmacManager
{
    /// <inheritdoc/>
    public HmacManagerOptions Options { get; }

    /// <summary>
    /// An implementation of <see cref="IHmacFactory"/> for creating <see cref="Hmac"/> objects. 
    /// </summary>
    protected readonly IHmacFactory Factory;

    /// <summary>
    /// An implementation of <see cref="IHmacResultFactory"/> for creating <see cref="HmacResult"/> objects. 
    /// </summary>
    protected readonly IHmacResultFactory ResultFactory;

    /// <summary>
    /// An implementation of <see cref="INonceCache"/> for storing nonce values.
    /// </summary>
    protected readonly INonceCache Cache;

    /// <summary>
    /// The <see cref="ILogger"/> signing and verification outcomes are recorded to.
    /// </summary>
    protected readonly ILogger Logger;

    private readonly TimeProvider Clock;

    /// <summary>
    /// Creates a <see cref="HmacManager"/> object that does not log.
    /// </summary>
    /// <param name="options"><see cref="HmacManagerOptions"/></param>
    /// <param name="factory"><see cref="IHmacFactory"/></param>
    /// <param name="resultFactory"><see cref="IHmacResultFactory"/></param>
    /// <param name="cache"><see cref="INonceCache"/></param>
    /// <returns>A <see cref="HmacManager"/> object.</returns>
    public HmacManager(
        HmacManagerOptions options,
        IHmacFactory factory,
        IHmacResultFactory resultFactory,
        INonceCache cache
    ) : this(options, factory, resultFactory, cache, NullLogger<HmacManager>.Instance)
    {
    }

    /// <summary>
    /// Creates a <see cref="HmacManager"/> object that records signing and verification outcomes
    /// to <paramref name="logger"/>.
    /// </summary>
    /// <param name="options"><see cref="HmacManagerOptions"/></param>
    /// <param name="factory"><see cref="IHmacFactory"/></param>
    /// <param name="resultFactory"><see cref="IHmacResultFactory"/></param>
    /// <param name="cache"><see cref="INonceCache"/></param>
    /// <param name="logger">The <see cref="ILogger"/> to record outcomes to.</param>
    /// <returns>A <see cref="HmacManager"/> object.</returns>
    public HmacManager(
        HmacManagerOptions options,
        IHmacFactory factory,
        IHmacResultFactory resultFactory,
        INonceCache cache,
        ILogger<HmacManager> logger
    ) : this(options, factory, resultFactory, cache, logger, TimeProvider.System)
    {
    }

    internal HmacManager(
        HmacManagerOptions options,
        IHmacFactory factory,
        IHmacResultFactory resultFactory,
        INonceCache cache,
        ILogger<HmacManager> logger,
        TimeProvider clock
    )
    {
        Options = options;
        Factory = factory;
        ResultFactory = resultFactory;
        Cache = cache;
        Logger = logger;
        Clock = clock;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Each way a request can fail verification is rejected — and logged and counted — separately.
    /// A single "verification failed" would be true but useless: an expired signature, a replayed
    /// nonce and a genuine signature mismatch have entirely different causes and entirely different
    /// fixes.
    /// </remarks>
    public async Task<HmacResult> VerifyAsync(HttpRequestMessage request)
    {
        var started = Clock.GetTimestamp();
        try
        {
            var (result, outcome) = await VerifyCoreAsync(request);

            HmacMetrics.VerificationCompleted(
                Options.Policy, Options.Scheme?.Name, outcome, Clock.GetElapsedTime(started), SigningFormatTag(result));

            return result;
        }
        catch (Exception e)
        {
            // Headers that do not parse throw from the parser. Anything else is a fault — a nonce
            // cache that cannot be reached fails closed by throwing — and is counted, so a store
            // outage shows on a dashboard as refusals rather than as a gap in traffic.
            var outcome = e is MissingHeaderException or BadHeaderFormatException
                ? HmacMetrics.VerificationOutcome.InvalidHeaders
                : HmacMetrics.VerificationOutcome.Error;

            HmacMetrics.VerificationCompleted(
                Options.Policy, Options.Scheme?.Name, outcome, Clock.GetElapsedTime(started));

            throw;
        }
    }

    private async Task<(HmacResult Result, string Outcome)> VerifyCoreAsync(HttpRequestMessage request)
    {
        if (!TryParseHmac(request.Headers, out var incomingHmac) || incomingHmac is null)
        {
            HmacLog.VerificationHeadersMissing(
                Logger, request.Method, request.RequestUri, Options.Policy, Options.Scheme?.Name);

            return (ResultFactory.Failure(), HmacMetrics.VerificationOutcome.HeadersMissing);
        }

        if (!incomingHmac.DateRequested.HasValidDateRequested(Options.MaxAgeInSeconds, Options.ClockSkewInSeconds, Clock))
        {
            HmacLog.VerificationRequestExpired(
                Logger, Options.Policy, incomingHmac.DateRequested, Options.MaxAgeInSeconds);

            return (ResultFactory.Failure(), HmacMetrics.VerificationOutcome.Expired);
        }

        if (incomingHmac.SigningFormat < Options.MinimumSigningFormat)
        {
            HmacLog.VerificationSigningFormatRefused(
                Logger, Options.Policy, incomingHmac.SigningFormat, Options.MinimumSigningFormat);

            return (ResultFactory.Failure(), HmacMetrics.VerificationOutcome.SigningFormatRefused);
        }

        var hmacVerification = await Factory.CreateAsync(request, incomingHmac);
        if (!hmacVerification.IsVerified(incomingHmac))
        {
            HmacLog.VerificationSignatureMismatch(Logger, Options.Policy, Options.Scheme?.Name);
            HmacLog.VerificationSignatureMismatchDetail(
                Logger,
                Options.Policy,
                hmacVerification.Signature,
                hmacVerification.SigningContent,
                incomingHmac.Signature);

            return (ResultFactory.Failure(), HmacMetrics.VerificationOutcome.SignatureMismatch);
        }

        // The request can expire while its signature is computed. Checked again here, before the
        // cache, because a cache implementing TryAddAsync directly need not guard against an
        // expiry in the past, and some stores throw on one. It is also what makes the cache's
        // answer unambiguous: a refusal after this point is a replay, however long the store
        // takes to give it.
        if (!incomingHmac.DateRequested.HasValidDateRequested(Options.MaxAgeInSeconds, Options.ClockSkewInSeconds, Clock))
        {
            HmacLog.VerificationRequestExpired(
                Logger, Options.Policy, incomingHmac.DateRequested, Options.MaxAgeInSeconds);

            return (ResultFactory.Failure(), HmacMetrics.VerificationOutcome.Expired);
        }

        if (!await Cache.TryAddAsync(incomingHmac.Nonce, incomingHmac.DateRequested, TimeSpan.FromSeconds(Options.MaxAgeInSeconds)))
        {
            HmacLog.VerificationNonceReplayed(Logger, Options.Policy, incomingHmac.Nonce);

            return (ResultFactory.Failure(), HmacMetrics.VerificationOutcome.Replayed);
        }

        HmacLog.RequestVerified(
            Logger, request.Method, request.RequestUri, Options.Policy, Options.Scheme?.Name);

        return (ResultFactory.Success(hmacVerification), HmacMetrics.VerificationOutcome.Verified);
    }

    /// <inheritdoc/>
    public async Task<HmacResult> SignAsync(HttpRequestMessage request)
    {
        Hmac? hmac;
        try
        {
            hmac = await Factory.CreateAsync(
                request, Options.Policy, Options.Scheme, Options.SigningFormat);
            if (hmac is not null)
            {
                request.Headers.ReplaceHmacHeaders(Options.HeaderBuilder.CreateBuilder(Options, hmac).Build());
            }
        }
        catch
        {
            // The cause goes to the caller and not to the log: its message can contain the signing
            // content, which is only ever logged at Trace.
            RecordSigningFailure(request);
            throw;
        }

        if (hmac is null)
        {
            RecordSigningFailure(request);
            return ResultFactory.Failure();
        }

        HmacLog.RequestSigned(
            Logger, request.Method, request.RequestUri, Options.Policy, Options.Scheme?.Name, hmac.Nonce);
        HmacLog.SigningContentComputed(Logger, Options.Policy, hmac.SigningContent);
        HmacMetrics.SigningCompleted(Options.Policy, Options.Scheme?.Name, HmacMetrics.SigningOutcome.Signed);

        return ResultFactory.Success(hmac);
    }

    private string? SigningFormatTag(HmacResult result) =>
        result.Hmac is null ? null
        : Options.HasCustomSigningContent ? HmacMetrics.CustomSigningFormat
        : result.Hmac.SigningFormat.ToString(CultureInfo.InvariantCulture);

    private void RecordSigningFailure(HttpRequestMessage request)
    {
        HmacLog.SigningFailed(
            Logger, request.Method, request.RequestUri, Options.Policy, Options.Scheme?.Name);
        HmacMetrics.SigningCompleted(
            Options.Policy, Options.Scheme?.Name, HmacMetrics.SigningOutcome.Failed);
    }

    /// <summary>
    /// Attempts to parse the provided HTTP request headers into an <see cref="Hmac"/> object.
    /// </summary>
    /// <param name="headers">The <see cref="HttpRequestHeaders"/> to parse.</param>
    /// <param name="value">
    /// When this method returns, contains the parsed <see cref="Hmac"/> object if parsing was successful;
    /// otherwise, <c>null</c>.
    /// </param>
    /// <returns>
    /// <c>true</c> if parsing was successful and a valid <see cref="Hmac"/> object was created; otherwise, <c>false</c>.
    /// </returns>
    private bool TryParseHmac(HttpRequestHeaders headers, out Hmac? value)
    {
        // Read before the parser, which enumerates every header and so rewrites the ones .NET knows.
        var hasHeaderValues = headers.TryParseHeaders(
            Options.Scheme, SigningFormats.Version2, out var headerValues);

        var hmacPartial = Options.HeaderParser.CreateParser(headers).Parse(out var signature);
        var signingFormat = SigningFormats.FromSignature(signature);
        if (signingFormat == SigningFormats.Version1)
        {
            hasHeaderValues = headers.TryParseHeaders(Options.Scheme, signingFormat, out headerValues);
        }

        // Format 2 signs the names, so it is verified against the ones this manager is configured
        // with rather than the ones the caller sent.
        value = !hasHeaderValues ? null : new Hmac
        {
            Policy = signingFormat == SigningFormats.Version2 ? Options.Policy : hmacPartial.Policy,
            Scheme = signingFormat == SigningFormats.Version2 ? Options.Scheme?.Name : hmacPartial.Scheme,
            Signature = signature ?? string.Empty,
            DateRequested = hmacPartial.DateRequested,
            Nonce = hmacPartial.Nonce,
            HeaderValues = headerValues,
            SigningFormat = signingFormat
        };

        return value is not null;
    }
}
