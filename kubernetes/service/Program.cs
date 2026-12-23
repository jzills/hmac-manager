using HmacManager.Diagnostics;
using HmacManager.Kubernetes;
using HmacManager.Mvc.Extensions;
using Microsoft.AspNetCore.Http.Features;
using OpenTelemetry.Metrics;

Banner.Print();

var builder = WebApplication.CreateBuilder(args);

// Load the chart-generated policy config mounted at a well-known path.
// optional: true so the app starts normally outside Kubernetes.
// reloadOnChange: true lets HmacManager pick up edits (e.g. a rotated key) without
// a pod restart — see HmacPolicyCollectionReloader in the HmacManager library.
// Private keys are never written to this file — they arrive via a separate mounted
// Secret volume, read below via AddKeyPerFile, so ordering is not a concern.
builder.Configuration.AddJsonFile("/etc/hmac-manager/config.json", optional: true, reloadOnChange: true);

// Private keys, one file per policy, named to match the "HmacManager:{i}:Keys:PrivateKey"
// config path (KeyPerFile's default "__" section delimiter, mirroring the JSON structure
// above). Mounted from a projected Secret volume so, like config.json, it can be watched
// and reloaded — see kubernetes/chart/templates/deployment.yaml.
builder.Configuration.AddKeyPerFile("/etc/hmac-manager/secrets", optional: true, reloadOnChange: true);

// The operator writes both, possibly after this pod starts, and removes the last policy by writing
// an empty list. Neither is a fault: with no policies the service runs and refuses every request.
builder.Services.AddHmacManagerWithOptionalPolicies(builder.Configuration.GetSection("HmacManager"));

// With a Redis connection string, policies on the Distributed nonce cache (every policy, when the
// chart enables Redis) claim each nonce in Redis with one atomic SET NX, so of several copies of a
// request spread across replicas exactly one is accepted. Without one, the Distributed type falls
// back to the library's in-process cache, which is not shared — hence the warning below. The keys
// are the ones the earlier IDistributedCache-based cache wrote, so a rolling upgrade keeps them.
var redisConnectionString = builder.Configuration.GetConnectionString("Redis");
if (!string.IsNullOrWhiteSpace(redisConnectionString))
{
    builder.Services.AddStackExchangeRedisNonceCache(options =>
        options.Configuration = redisConnectionString);
}
builder.Services.AddScoped<ExtAuthzHandler>();
builder.Services.AddScoped<SignHandler>();

// The dev-only signing helper listens on a dedicated port so a request whose
// original path is "/sign" arriving on the main (verify) port can never reach
// SignHandler — which would return 200 and let the waypoint forward an
// unverified request. The sign port is opened only in Development and is not
// exposed by the Kubernetes Service, so the mesh cannot route to it.
var signPort = builder.Configuration.GetValue("SignPort", 8081);

// Prometheus metrics — HmacManager's verification outcomes and durations, and ASP.NET Core's
// own request metrics — on a port of their own, for the same reason as the sign port: Envoy
// forwards the original request's path to the verify port, so a /metrics route there would
// answer 200 to a request for /metrics, and the waypoint would let it through unverified.
var metricsEnabled = builder.Configuration.GetValue("Metrics:Enabled", true);
var metricsPort = builder.Configuration.GetValue("Metrics:Port", 9464);
if (metricsEnabled)
{
    builder.Services.AddOpenTelemetry().WithMetrics(metrics => metrics
        .AddMeter(HmacManagerDiagnostics.MeterName, "Microsoft.AspNetCore.Hosting")
        // ASP.NET Core's buckets start at 5 ms, and a check takes about one: the same buckets as
        // the verification itself, so the two latency panels can be read against each other.
        .AddView("http.server.request.duration", new ExplicitBucketHistogramConfiguration
        {
            Boundaries = [.. HmacMetrics.DurationBuckets]
        })
        .AddPrometheusExporter());
}

var extraUrls = new List<string>();
if (builder.Environment.IsDevelopment())
{
    extraUrls.Add($"http://+:{signPort}");
}
if (metricsEnabled)
{
    extraUrls.Add($"http://+:{metricsPort}");
}
if (extraUrls.Count > 0)
{
    var urls = (builder.Configuration[WebHostDefaults.ServerUrlsKey] ?? "http://+:8080")
        .Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Concat(extraUrls)
        .ToArray();

    builder.WebHost.UseUrls(urls);
}

var app = builder.Build();

if (string.IsNullOrWhiteSpace(redisConnectionString))
{
    app.Logger.LogWarning(
        "No Redis connection string configured (ConnectionStrings__Redis). The nonce " +
        "cache is in-process and is NOT shared across replicas — run a single replica " +
        "or configure Redis for multi-replica replay protection.");
}

#if NET9_0_OR_GREATER
if (metricsEnabled)
{
    // ASP.NET Core's request metrics are the ext-authz checks' own: leave out the scrapes and the
    // development signing helper, or every /sign call would count as a check that allowed.
    // MetricsDisabled is .NET 9+; the image ships net10.0, so the net8.0 build goes without.
    app.Use((ctx, next) =>
    {
        var port = ctx.Connection.LocalPort;
        if ((port == metricsPort || port == signPort) && ctx.Features.Get<IHttpMetricsTagsFeature>() is { } tags)
        {
            tags.MetricsDisabled = true;
        }

        return next(ctx);
    });
}
#endif

if (app.Environment.IsDevelopment())
{
    // Branch on the connection's local port instead of MapPost so /sign is bound
    // to the sign port only. On the main verify port this predicate is false and
    // the request falls through to the ext-authz verification fallback below.
    app.UseWhen(
        ctx => ctx.Connection.LocalPort == signPort
            && HttpMethods.IsPost(ctx.Request.Method)
            && ctx.Request.Path == "/sign",
        branch => branch.Run(async ctx =>
        {
            var request = await ctx.Request.ReadFromJsonAsync<SignRequest>();
            var handler = ctx.RequestServices.GetRequiredService<SignHandler>();

            IResult result = request is null
                ? Results.BadRequest("Invalid sign request body.")
                : await handler.SignAsync(request);

            await result.ExecuteAsync(ctx);
        }));
}

if (metricsEnabled)
{
    // Terminal on the metrics port: /metrics is the scrape, and anything else is a 404 rather
    // than falling through to the ext-authz handler below.
    app.UseWhen(
        ctx => ctx.Connection.LocalPort == metricsPort,
        branch =>
        {
            branch.UseOpenTelemetryPrometheusScrapingEndpoint();
            branch.Run(ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            });
        });
}

// Catch-all: Envoy HTTP ext-authz forwards the original request's method and path
// to the ext-authz service, so this must match any method and any path.
app.MapFallback(async (HttpContext ctx, ExtAuthzHandler handler) =>
    await handler.CheckAsync(ctx));

app.Run();
