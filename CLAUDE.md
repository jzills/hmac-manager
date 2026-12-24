# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build & Test Commands

All commands run from the respective project directory.

```bash
# Build the library
cd src/HmacManager && dotnet build

# Run all unit tests
cd test/HmacManager.Tests && dotnet test

# Run a single test class
cd test/HmacManager.Tests && dotnet test --filter "ClassName=Test_InMemory_ReplayAttack"

# Run a single test method
cd test/HmacManager.Tests && dotnet test --filter "FullyQualifiedName~MethodName"

# Run with coverage
cd test/HmacManager.Tests && dotnet test --collect:"XPlat Code Coverage"
```

The library targets `net8.0` and `net10.0`. Integration tests (`test/HmacManager.IntegrationTests`) require a running Redis instance on the default port.

The opt-in Redis nonce cache package is its own project beside the library:

```bash
cd src/HmacManager.StackExchangeRedis && dotnet build
cd test/HmacManager.StackExchangeRedis.Tests && dotnet test     # needs Redis on the default port, like test/HmacManager.IntegrationTests
```

The TypeScript client is a separate toolchain, in `client/lib`:

```bash
cd client/lib && npm ci

npm run typecheck     # tsc --noEmit over src and test — the only type gate
npm run build         # Vite; also the only thing that exercises src/index.ts
npx vitest run        # the suite
npx vitest run test/hmac-manager-verify.test.ts   # one file
```

Run all three. `npm run build` does not check the types of `src` and `vitest` does not either — see the `pr.yml` section below. What the build does check, in its `postbuild` step, is that the types of the built package resolve for a consumer on `nodenext` (`test-package/`): a declaration import without an extension turns every type into `any` without an error.

## Architecture Overview

HmacManager is an ASP.NET Core HMAC authentication library. It supports both server-side request verification and client-side request signing via `HttpClient`. The two primary integration paths are:

1. **Server (verifying)**: Register via `services.AddHmacManager(...)` + `builder.AddHmac(...)`. Requests are validated by `HmacAuthenticationHandler` (in `src/HmacManager/Mvc/`).
2. **Client (signing)**: Register via `httpClientBuilder.AddHmacHttpMessageHandler(...)`. `HmacDelegatingHandler` signs outgoing requests automatically.

### Core signing flow

`IHmacManager` (`src/HmacManager/Components/HmacManager.cs`) is the central type. `SignAsync(HttpRequestMessage)` creates an `Hmac`, computes a signature, and attaches headers. `VerifyAsync(HttpRequestMessage)` parses incoming headers, recomputes the signature, and compares.

Signature computation lives in `HmacSignatureProvider` → `HmacFactory` → hash generators in `src/HmacManager/Components/Hashing/Generators/`. The signing content string is built by implementations of `ISigningContentBuilder`, in one of two formats (`SigningFormats.cs`). Format 2 (`SigningContentBuilderVersion2`, one labeled field per line) is what v3.0.0 signs, and its signature is sent as `2.<base64>`; the prefix is part of `Hmac.Signature` and is derived from the content, so header builders and parsers never handle it. Format 1 (`SigningContentBuilder`, colon-joined, ambiguous) is still accepted unless the policy's `MinimumSigningFormat` is 2, and goes in 4.0. A policy with its own builder (`SigningContentBuilder.IsCustom`) has no format.

### Policies and schemes

- **`HmacPolicy`** (`src/HmacManager/Policies/`) is the top-level configuration unit: it holds `KeyCredentials`, hash `Algorithms`, an optional `Nonce` cache config, and a `SchemeCollection`.
- **`Scheme`** (`src/HmacManager/Schemes/`) is a named set of required HTTP headers whose values are included in the signature, enabling scoped authentication contexts.
- Policies are stored in `IHmacPolicyCollection`, which is registered as either singleton (static) or scoped (dynamic/DB-driven).

### Nonce caching

`INonceCache` (`src/HmacManager/Caching/`) prevents replay attacks. Its contract is one operation, `TryAddAsync(nonce, dateRequested, maxAge)`: claim the nonce until `dateRequested + maxAge`, atomically, and refuse one whose expiry has passed. It is the interface's only member. The public `NonceCache` base class owns the past-expiry guard and the TTL: `TryAddCoreAsync(nonce, timeToLive)` receives the time left in the window, relative and rounded up to a whole second, because `RedisCache` truncates TTLs to seconds and would otherwise drop an entry while its signature still verifies. A `false` from `TryAddCoreAsync` therefore only ever means already-claimed. `HmacManager.VerifyAsync` re-checks the request date immediately before the cache, so an expired request never reaches it (a cache implementing `TryAddAsync` directly need not guard) and any refusal is logged as a replay, not an expiry. The built-ins are `NonceMemoryCache` (in-process, atomic under striped locks, in a `MemoryCache` of its own, `NonceMemoryStore`, because a size limit or compaction of the application's `IMemoryCache` would drop live nonces) and `NonceDistributedCache` (any `IDistributedCache`, check-then-set, TTL fixed before its read so `RedisCache` never sees a past expiry). The `Nonce` config on a policy selects which to use. With no `IDistributedCache` registered, `AddHmacManager` falls back to `MemoryDistributedCache`, which shares nothing between instances; `DistributedNonceCacheFallbackCheck` (a hosted service, `src/HmacManager/Mvc/Extensions/Internal/`) logs that at startup as event 1203, unless `AddNonceCache` replaced `Distributed` (it knows from a `NonceCacheReplacement` marker, so the replacement cache is not constructed early) or a cache collection of the application's own is registered. Scoped policies are not checked. `AddNonceCache(NonceCacheType, …)` (`src/HmacManager/Mvc/Extensions/IServiceCollectionExtensions.cs`) is the extension point: it puts an application's cache behind one type and leaves the built-in behind the other, which is then never constructed. It registers a plain singleton `NonceCacheRegistration`, not a keyed service, because the collection is built on every request and resolving a keyed service throws on a container without keyed support. A replacement on a store a built-in has been writing to keys with `NonceCache.CreateKey`, so nonces recorded before the switch stay claimed. The opt-in `HmacManager.StackExchangeRedis` package (`src/HmacManager.StackExchangeRedis/`) is the first such replacement: `AddStackExchangeRedisNonceCache` puts `RedisNonceCache` (one `SET NX` per claim) behind `Distributed`, so no new `NonceCacheType` exists and configuration, the operator and the chart are unchanged. It connects lazily and asynchronously on the first claim, owns and disposes a connection only if it opened it, rethrows a Redis fault after logging it (fail closed: the request errors rather than being accepted unprotected), and has its own log catalogue, `Diagnostics/RedisNonceCacheLog.cs`, in the range 1400–1499. Its options mirror `RedisCacheOptions` so `InstanceName` lines its keys up with a `RedisCache` the built-in cache was using. The ext-authz service uses it: with `ConnectionStrings:Redis` set, `kubernetes/service/Program.cs` calls `AddStackExchangeRedisNonceCache` (no `InstanceName`, matching the keys its earlier `AddStackExchangeRedisCache` wrote, so a rolling upgrade keeps them). The TypeScript `NonceStore.tryAdd` mirrors the same contract.

### Logging

Every log message the library can emit is declared in one place: `src/HmacManager/Diagnostics/HmacLog.cs`, an
`internal static partial class` of `[LoggerMessage]` source-generated methods. The two container
projects have their own equivalents — `kubernetes/operator/Diagnostics/OperatorLog.cs` and
`kubernetes/service/Diagnostics/ServiceLog.cs`.

Rules when adding a message:

- **Declare it in the catalogue, never inline.** Call sites stay one line (`HmacLog.X(Logger, …)`),
  and the catalogue stays reviewable as a whole — which is what makes "no message can leak a key"
  checkable rather than aspirational.
- **Event ids are a contract.** Take the next free id in the right range (documented at the top of
  each catalogue); never reuse an id for a different event. The library's ids are published in
  `site/content/docs/reference/log-events.md`, which is the page a reader is pointed at from
  `src/HmacManager/README.md` and from the logging docs — add the id there in the same change.
- **Never log a private key.** `test/HmacManager.Tests/Diagnostics/` asserts this over the full sign/verify path
  with all levels enabled.
- **Levels**: `Information` only for events an operator needs unprompted (the live policy set
  changing); `Warning` for a recognized signing attempt that was rejected (expired, replayed,
  mismatched) and for server-side faults (failed reloads, an unregistered cache); `Debug` for
  per-request outcomes and for unrecognized input a caller can send unbounded (no header,
  unparseable headers, an unknown policy name); `Trace` for signing content and signatures. Do not
  put caller-controlled rejections at `Warning` — an edge deployment must not be drivable to
  unbounded `Warning` volume.

Loggers are never required. Public types (`HmacManager`, `HmacManagerFactory`,
`HmacDelegatingHandler`, `HmacAuthenticationContextProvider`) keep their original constructor and
gain an overload that takes a logger; the original delegates with `NullLogger`. DI prefers the
logging overload, so applications get logging without opting in and binary compatibility is
preserved.

`HmacPolicyCollectionReloader` is the exception to normal DI: it is constructed during
`AddHmacManager` so no configuration change is missed before the first request, which is before any
`IServiceProvider` exists. It is registered as an `IHostedService` purely so the container can hand
it the real logger (`UseLogger`) and so it can report the live policy set at startup.

### Metrics

Every instrument the library records is declared in `src/HmacManager/Diagnostics/HmacMetrics.cs`, on a static `Meter` named `HmacManager` (`HmacManagerDiagnostics.MeterName`, the one public type). Same reasons as the log catalogue: call sites stay one line, and the rules below are checkable because the whole contract is in view.

- **Instrument names, tag names and outcome values are a contract** with every dashboard and alert built on them. They are published in `site/content/docs/reference/metrics.md`, and the chart's Grafana dashboard queries them (`kubernetes/chart/dashboards/gen-dashboard.py` generates `hmac-manager.json`; edit the script, regenerate, commit both). Change all three together.
- **No tag carries a value a caller chose.** A policy or scheme name becomes a tag only once it has resolved to a configured one; an unresolved name came off a request header, and tagging it would let anyone mint unbounded series. So `unknown_policy` has no policy tag and `unknown_scheme` no scheme tag. Never a nonce, signature or key. `test/HmacManager.Tests/Diagnostics/Test_HmacMetrics.cs` asserts the caller's names never appear.
- **Each request is counted once.** `HmacManager.VerifyAsync` counts from a parsed request onward (and classifies a parser exception as `invalid_headers`, any other as `error`); `HmacAuthenticationContextProvider` counts only refusals before a manager exists; `HmacAuthenticationHandler` counts `keys_rejected`; the ext-authz service's `ExtAuthzHandler` counts `unsigned` (no HMAC `Authorization` header), which the provider leaves uncounted because in an application it may be an anonymous request — the library's `InternalsVisibleTo HmacManager.Kubernetes` exists for this. A provider that resolves a manager counts nothing itself.

The ext-authz service exports them, with ASP.NET Core's `Microsoft.AspNetCore.Hosting` meter, through OpenTelemetry's Prometheus exporter (only ever a beta, and the 1.20 line because 1.21 dropped `net8.0`) on **its own port**, `Metrics:Port` (9464). Never on the verify port: Envoy forwards the original path there and treats `200` as allow, so a `/metrics` route on it would let any request for `/metrics` through unverified. The chart's `metrics.*` values are opt-in and `deployment.yaml` refuses a metrics port equal to the verify or signing port.

### DI wiring

`IServiceCollectionExtensions.AddHmacManager()` (`src/HmacManager/Mvc/Extensions/`) registers all internal services. `IHmacManagerFactory` is the DI-resolvable entry point to obtain an `IHmacManager` for a named policy at runtime.

### Key types at a glance

| Type | Location | Purpose |
|---|---|---|
| `IHmacManager` | `src/HmacManager/Components/Interfaces/` | Sign / verify requests |
| `IHmacManagerFactory` | `src/HmacManager/Components/Interfaces/` | Resolve manager by policy name |
| `HmacPolicy` | `src/HmacManager/Policies/` | Top-level auth configuration |
| `Scheme` | `src/HmacManager/Schemes/` | Named header set included in signature |
| `HmacResult` | `src/HmacManager/Components/` | Result of sign/verify (success + `Hmac` snapshot) |
| `HmacDelegatingHandler` | `src/HmacManager/Mvc/` | Auto-signs outgoing `HttpClient` requests |
| `HmacAuthenticationHandler` | `src/HmacManager/Mvc/` | ASP.NET Core auth scheme handler |
| `HmacEvents` | `src/HmacManager/Mvc/` | Hooks: `OnValidateKeys`, `OnAuthSuccess`, `OnAuthFailure` |

### Test layout

Every shipped project has its own directory under `src/` (`src/HmacManager/HmacManager.csproj`, `src/HmacManager.StackExchangeRedis/HmacManager.StackExchangeRedis.csproj`), and every test project its own under `test/`, named after the project it tests (`test/HmacManager.Tests`, `test/HmacManager.IntegrationTests`, `test/HmacManager.Operator.Tests`, `test/HmacManager.StackExchangeRedis.Tests`, `test/HmacManager.Kubernetes.Tests`); `test/fixtures/` and `test/Data/` are shared. Keep it that way: an SDK project compiles every `.cs` file beneath its directory, so a project nested inside another one's folder is compiled into it. The unit tests mirror the source structure under `test/HmacManager.Tests/`. Shared test data and helpers are in `test/HmacManager.Tests/Common/`. The library exposes internals to `HmacManager.Tests` via `InternalsVisibleTo`. The TypeScript client has its own flat suite under `client/lib/test/`. The Redis package's suite is `test/HmacManager.StackExchangeRedis.Tests/`, against a real Redis: it includes switching from `UseDistributedCache` over `RedisCache`, two service providers sharing one Redis, and the full ASP.NET Core pipeline with Redis unreachable.

**`test/fixtures/signing-parity.json` is the contract between the two.** It holds requests with their
expected signing content and signature, and both suites assert against it —
`test/HmacManager.Tests/Components/SigningContent/Test_SigningContentParity.cs` and
`client/lib/test/signing-parity.test.ts`. It is the only thing that stops the two implementations
drifting into being perfectly self-consistent and unable to talk to each other, which is what had
already happened: the signing content was hashed as UTF-8 in .NET and as one byte per UTF-16 code
unit in TypeScript, and every request whose scheme headers carried a non-ASCII character got a
different signature from each, with nothing to distinguish the rejection from a forgery.

It is generated by `test/fixtures/gen-signing-parity.mjs`, which deliberately shares no code with
either implementation — agreeing with it is evidence rather than a tautology. **Add a case by editing
the generator and regenerating. Never regenerate to make a failure go away**: a diff in that file is
a change to the wire format, and noticing it is the entire point.

`client/lib/test/node-round-trip.test.ts` covers what an in-process test cannot — a signed request
over a real socket into a real `node:http` server, which is what exercises `fromNodeRequest`'s URL
reconstruction and body handling.

### Sample layout

Every sample under `samples/` is the same exchange — a client signing requests to an API
that verifies them — with **one** thing changed, so a diff between two of them is the
feature. That only holds if everything else is identical, so they all share one key pair,
one policy name (`MyPolicy`), one scheme (`RequireAccountAndEmail`) and one pair of
scheme headers. Changing those in one sample without a reason breaks the comparison that
makes the set worth having.

- **One project per directory, no `src/` level.** `Api/Api.csproj`, not
  `Api/src/Api.csproj`, so `dotnet run --project Api` — the command every README has
  always printed — actually works.
- **One README per sample, at its root.** The per-project `Api/README.md` and
  `Web/README.md` files are gone; they duplicated the docs site and were what went stale
  (two were empty, two said "We're working here"). Explanation belongs in
  `site/content/docs/`; a sample README says what to run and what to look at.
- **Ports are assigned, not scaffolded**: `51N0` for the Api and `51N1` for the client,
  `5200` for the Node API. They are listed in `samples/README.md`. Two samples previously
  shared a port and neither could run beside the other.
- **Plain HTTP.** No development certificate, and no `NODE_TLS_REJECT_UNAUTHORIZED=0` in
  a sample teaching people to authenticate requests.
- **Link the client library, never a tarball.** `"hmac-manager": "file:../../../client/lib"`.
  A `.tgz` reference is gitignored, so the sample cannot install from a clean clone.

### Documentation

User-facing documentation lives in **one** place: `site/content/docs/`, published to
<https://j.zills.io/hmac-manager/>. The READMEs are deliberately thin — each is a summary,
an install snippet and links into the site — because each one is rendered by a host that shows
nothing else (`src/HmacManager/README.md` and `src/HmacManager.StackExchangeRedis/README.md` on nuget.org via `PackageReadmeFile`, `client/lib/README.md` on
npmjs.com, `kubernetes/chart/README.md` on Artifact Hub, the two `kubernetes/*/README.md` on Docker
Hub). Those three keep their reference tables, since those platforms will not follow a link.

**Document a behaviour change in `site/content/docs/`, not in a README.** Sections map to surfaces:
`concepts/` is the vocabulary shared by all three implementations, then `dotnet/`, `kubernetes/`
and `client/`, with lookup tables under `reference/`. Prose is hand-authored — there is no
generator from the READMEs, so a claim in the docs is only as accurate as the person who wrote it;
verify API names against the source before writing them down.

Release notes are one file per release, `release-notes/<tag>.md`, read by the site's Releases page and by `.github/scripts/create-release.sh`, which puts them at the top of the GitHub release. Load the repo-local skills in `.claude/skills/` before writing: `hm-voice` for any text a reader sees, and `hm-release-notes` for a release's notes.

`site/` is a self-contained Hugo site; `hugo server` from that directory previews it. See the
`pages.yml` section below for how it is built and published, and why the `gh-pages` branch needs
care.

## CI/CD Pipelines

All pipelines are defined under `.github/workflows/`. Dependabot is configured separately at `.github/dependabot.yml`.

`pages.yml` builds and publishes the documentation site under `site/` (Hugo + Hextra) to the `gh-pages` branch, which it shares with the Helm chart HTTP repository — see its section below before changing anything that writes to that branch.

The per-artifact release pipelines (`release.yml` for the NuGet package, `redis-release.yml` for the `HmacManager.StackExchangeRedis` NuGet package, `npm-release.yml` for the TypeScript client npm package, `service-release.yml` for the ext-authz service image, `operator-release.yml` for the policy operator image, and `chart-release.yml` for the Helm chart) are driven by prefixed tags that `tag.yml` pushes on a release-branch merge — the end-to-end release process for each artifact is documented in [RELEASING.md](RELEASING.md). Each of these pipelines also creates a GitHub Release for its tag via `.github/scripts/create-release.sh` (uniform `HmacManager (<Kind>)` titles, marked latest, with install info and an auto-generated changelog scoped to the previous same-prefix tag). Every pipeline's `publish` job runs in the `release` environment, which requires the maintainer's approval, so merging a release PR tags and tests but publishes nothing until the run is approved — see [RELEASING.md](RELEASING.md#approving-a-release). A job that names an environment which does not exist gets one created with no protection, so keep the name exactly `release`.

---

### `pr.yml` — PR Validation

**File**: `.github/workflows/pr.yml`

**Trigger**: Any pull request opened or updated targeting `main` or `develop`.

**Purpose**: Gate merges by verifying the full test suite passes. Runs unit, operator, service, client, CI-script, sample, Redis package, and integration tests as parallel jobs so a failure in one does not block feedback from the others.

**Jobs**:

#### `unit-tests`
1. Checks out the repository.
2. Installs .NET `8.0.x` and `10.0.x` (matching the library's target frameworks).
3. Restores dependencies in `test/HmacManager.Tests`.
4. Builds `test/HmacManager.Tests`.
5. Runs the unit test suite via `dotnet test`.

#### `operator-tests`
1. Checks out the repository.
2. Installs .NET `8.0.x` and `10.0.x`.
3. Restores dependencies in `test/HmacManager.Operator.Tests`.
4. Builds `test/HmacManager.Operator.Tests`.
5. Runs the operator test suite via `dotnet test` (rendering, mapping, validation, and status reconciliation for the `HmacPolicy` CRD controller under `kubernetes/operator/`).

#### `service-tests`
1. Checks out the repository.
2. Installs .NET `8.0.x` and `10.0.x`.
3. Restores, builds and runs `test/HmacManager.Kubernetes.Tests`: the ext-authz service's own startup through `WebApplicationFactory<Program>`, asserting which nonce cache it wires up with and without `ConnectionStrings:Redis`. Resolving the cache does not connect, so no Redis is needed. It runs as `Production`, as a pod does by default.

This is also the only PR job that compiles `kubernetes/service` outside `kubernetes-pr.yml`'s e2e run, which is skipped unless `kubernetes/**`, `src/**` or the workflow itself changed. `service-release.yml` runs it, and the Redis package suite the image ships, before publishing.

#### `client-tests`
1. Checks out the repository.
2. Installs Node `24.x`, with the npm cache keyed to `client/lib/package-lock.json`.
3. `npm ci` in `client/lib`.
4. `npm run typecheck` — `tsc --noEmit` over `src` and `test`. This is the only step here that checks types: vitest transpiles through esbuild without checking, and `vite-plugin-dts` prints `tsc`'s errors during the build but the build exits `0` regardless, so before this step a type error passed both.
5. `npm run build` — **not redundant with step 6**. Vitest only loads modules its tests import, so nothing exercises `src/index.ts`, the package entry point that `npm-release.yml` publishes; a broken import there fails the build and passes the tests.
6. Runs the TypeScript client suite via `npx vitest run`.

Mirrors the `test` job in `npm-release.yml`, which was the only place these ran until this job existed — at release time, on a tag, after the code had already merged.

The gate runs against `client/lib/tsconfig.typecheck.json`, which exists only because `tsconfig.json` is also what `vite-plugin-dts` reads: widening that file's `include` to cover the tests would emit a `.d.ts` for every test file into `dist/`.

#### `ci-script-tests`
1. Checks out the repository.
2. Runs `shellcheck` over `.github/scripts/*.sh`.
3. Runs the offline shell test suites for the release helpers: `previous-tag.test.sh`, `create-release.test.sh` (stubbed `gh`, no network) and `check-core-released.test.sh` (a throwaway git repository).

#### `sample-builds`
1. Checks out the repository.
2. Installs .NET `8.0.x` / `10.0.x` and Node `24.x`.
3. Runs `.github/scripts/verify-samples.sh`, which builds every `.csproj` under
   `samples/`, then runs the two Node samples end to end and asserts on their output —
   including the replay and tampering rejections.

Nothing in CI referenced `samples/` before this job, and it showed: the JavaScript
client sample depended on a `.tgz` that is gitignored and was never committed, so
`npm install` failed on any clean checkout; one sample was pinned to a released package
four minor versions behind the source beside it; and the run command in every README
named a directory that held no project. A build alone catches only the second, which is
why the Node samples are **run** rather than compiled. The script is also the local
command — `bash .github/scripts/verify-samples.sh`.

#### `redis-package-tests`
1. Checks out the repository.
2. Starts a Redis 7 instance using `supercharge/redis-github-action`.
3. Installs .NET `8.0.x` and `10.0.x`, then restores and builds `test/HmacManager.StackExchangeRedis.Tests`.
4. Waits for Redis to answer `PING` (`.github/scripts/wait-for-redis.sh`, RESP over `/dev/tcp`, no `redis-cli` needed). The fixtures connect once in a one-time setup, so a build served from cache that beats the container would fail every test in the fixture.
5. Runs the Redis package suite via `dotnet test`.

`redis-release.yml` runs the same suite before publishing.

#### `integration-tests`
1. Checks out the repository.
2. Starts a Redis 7 instance using `supercharge/redis-github-action`.
3. Pings Redis to confirm it is accepting connections before proceeding.
4. Installs .NET `8.0.x` and `10.0.x`.
5. Restores dependencies in `test/HmacManager.IntegrationTests`.
6. Builds `test/HmacManager.IntegrationTests`.
7. Runs the integration test suite via `dotnet test`.

**Branch protection**: The `Unit Tests`, `Operator Tests`, `Service Tests`, `Client Tests`, `CI Script Tests`, `Sample Builds`, `Redis Package Tests`, and `Integration Tests` checks, plus `kubernetes-pr.yml`'s `Detect Kubernetes changes`, `Helm Unit Tests` and `E2E Tests`, are required on `main` and `develop` by the repository rulesets (GitHub → Settings → Rules).

`kubernetes-pr.yml` deliberately has no `paths:` filter. A workflow a path filter never starts reports no check, and a required check that never reports leaves every other PR waiting forever. Its `changes` job diffs the PR against its base instead, and the Kubernetes jobs are *skipped* when nothing under `kubernetes/`, `src/` (both images are built from it) or the workflow changed. A skipped job satisfies a required check, and that cuts both ways: a job whose `needs` failed is skipped too, so if `changes` failed or was cancelled, Helm Unit Tests and E2E would pass without running. That is why `Detect Kubernetes changes` is itself required; leave it out and the gate fails open. Do not reintroduce a `paths:` filter on any workflow whose checks are required.

---

### `release.yml` — Pack and Publish to NuGet

**File**: `.github/workflows/release.yml`

**Trigger**: Push of a tag matching `nuget/v*`. These tags are not pushed by hand — `tag.yml` creates them when a `release/vX.Y.Z` PR is merged into `main` (see [RELEASING.md](RELEASING.md)). The pipeline never runs on a branch push.

**Purpose**: Validate the release candidate and publish the NuGet package. The version is derived from the tag name, making it explicit and auditable without requiring commit message conventions.

**Tag naming convention**: Release tags follow the pattern `nuget/vX.Y.Z` (e.g., `nuget/v2.7.0`). The `publish` job strips the `nuget/v` prefix and fails immediately if the remaining version does not match `X.Y.Z`.

**Jobs**:

#### `test`
1. Checks out the repository.
2. Starts a Redis 7 instance and verifies it is running.
3. Installs .NET `8.0.x` and `10.0.x`.
4. Runs the full unit test suite (`test/HmacManager.Tests`).
5. Runs the full integration test suite (`test/HmacManager.IntegrationTests`).

#### `publish` (runs only if `test` passes)
1. Checks out the repository with full git history (`fetch-depth: 0`).
2. Extracts the semantic version from the tag name by stripping the `nuget/v` prefix. Validates the result matches `X.Y.Z` and exits with an error if not.
3. Installs .NET `8.0.x` and `10.0.x`.
4. Packs the library in Release configuration with the extracted version: `dotnet pack --configuration Release -p:Version=X.Y.Z`.
5. Pushes the `.nupkg` to NuGet Gallery using `dotnet nuget push`. The `--skip-duplicate` flag prevents failure if the version was already published (safe to re-run).
6. Creates a GitHub Release for the tag via `.github/scripts/create-release.sh` — titled `HmacManager (NuGet) vX.Y.Z`, marked as latest, with install instructions and a changelog auto-generated since the previous `nuget/v*` tag.

**Publishing**: Trusted Publishing, not a stored API key. The `publish` job has `id-token: write`, and `NuGet/login@v1` exchanges GitHub's OIDC token for a NuGet key that lasts an hour and is good for one push. It needs a nuget.org Trusted Publishing policy (repository owner `jzills`, repository `hmac-manager`, workflow `release.yml`, environment `release`) and the `NUGET_USER` secret, the nuget.org profile name (not an email). nuget.org caps API keys at 30 days since August 2026 and expired older ones, which is what failed the first v2.14.0 push.

**Branch protection**: Gate the release at PR-merge time — require the `pr.yml` checks (`Unit Tests`, `Operator Tests`, `Integration Tests`) on `main` so a `release/*` PR only merges (and thus only tags) when green. The `nuget/v*` tag then triggers this pipeline, which re-runs `test` before `publish`.

**Typical workflow**:
```bash
# Cut a release branch, bump src/HmacManager/HmacManager.csproj <Version>, then open a PR to main.
# Merging the PR tags nuget/vX.Y.Z, which triggers this pipeline. See RELEASING.md.
git checkout -b release/v2.7.0
# bump <Version>, commit, push, then: gh pr create --base main ... && gh pr merge
```

---

### `redis-release.yml` — Pack and Publish the Redis Nonce Cache to NuGet

**File**: `.github/workflows/redis-release.yml`

**Trigger**: Push of a tag matching `redis/v*`, created by `tag.yml` when a `release/redis/vX.Y.Z` PR is merged into `main` (see [RELEASING.md](RELEASING.md#redis-package)).

**Jobs**:

#### `test`
Starts Redis 7, builds `test/HmacManager.StackExchangeRedis.Tests`, waits for Redis to answer `PING`, and runs the suite.

#### `publish` (runs only if `test` passes)
1. Extracts the version by stripping the `redis/v` tag prefix (fails if not `X.Y.Z`).
2. Runs `.github/scripts/check-core-released.sh`: the package's project reference to `src/HmacManager` becomes a NuGet dependency on `HmacManager` at `src/HmacManager/HmacManager.csproj`'s `<Version>`, so it fails unless that version's `nuget/v` tag exists and `src/HmacManager/` (README aside) is unchanged since. Changes to the package itself do not count. Otherwise the package could ship depending on an `HmacManager` that lacks code it calls. Release `HmacManager` first.
3. Packs `src/HmacManager.StackExchangeRedis` with **`-p:RedisPackageVersion`**, never `-p:Version`: a `-p:` property is global, so `Version` reaches the project reference too and the packed dependency becomes `HmacManager >= <the package's own version>`. Checked by packing both ways.
4. Pushes to NuGet (`--skip-duplicate`) through Trusted Publishing, as `release.yml` does, with a policy of its own for the workflow file `redis-release.yml`.
5. Creates a GitHub Release titled `HmacManager (Redis) vX.Y.Z`, with a changelog scoped to the previous `redis/v*` tag.

The project's own `<Version>` is `0.0.0` until the first release branch bumps it, because `tag.yml`'s `merge-back` fails a release branch with no changes against `develop`.

---

### `npm-release.yml` — Build and Publish to npm

**File**: `.github/workflows/npm-release.yml`

**Trigger**: Push of a tag matching `npm/v*`, created by `tag.yml` when a `release/npm/vX.Y.Z` PR is merged into `main` (see [RELEASING.md](RELEASING.md)).

**Purpose**: Test, build, and publish the TypeScript client library (`client/lib/`) to npmjs.com as `hmac-manager`.

**Jobs**:

#### `test`
1. Checks out the repository and installs Node `24.x` (with npm cache keyed to `client/lib/package-lock.json`).
2. `npm ci`, `npm run typecheck`, `npm run build` (Vite), and `vitest run` in `client/lib` — the same four steps as the `client-tests` job in `pr.yml`.

#### `publish` (runs only if `test` passes)
1. Extracts the semantic version by stripping the `npm/v` tag prefix (fails if not `X.Y.Z`).
2. Sets the package version from the tag (`npm version --no-git-tag-version`), builds, and publishes to https://registry.npmjs.org. If the version already exists on the registry, the publish is skipped (safe to re-run).
3. Creates a GitHub Release for the tag via `.github/scripts/create-release.sh` — titled `HmacManager (NPM) vX.Y.Z`, with install instructions and a changelog scoped to the previous `npm/v*` tag.

**Publishing**: Trusted Publishing, with no stored token. The `publish` job has `id-token: write`, and `npm publish` exchanges GitHub's OIDC token itself, so never set `NODE_AUTH_TOKEN` there. It needs a trusted publisher on npmjs.com (user `jzills`, repository `hmac-manager`, workflow `npm-release.yml`, environment `release`, with `npm publish` allowed) — see [RELEASING.md](RELEASING.md#npm-trusted-publishing). `package.json`'s `repository.url` has to name this repository.

---

### `pages.yml` — Build and Publish the Documentation Site

**File**: `.github/workflows/pages.yml`

**Triggers**: pushes to `develop` and pull requests touching `site/**`, `assets/**`, `release-notes/**` (the Releases page renders them, and back-merges touch nothing else) or the workflow itself, plus `workflow_dispatch`. Built on both; published only from `develop`, so a PR that breaks the site fails before deploy time.

**Purpose**: build the Hugo site under `site/` and publish it to the `gh-pages` branch.

**The constraint that shapes this pipeline**: `gh-pages` is *also* the Helm chart HTTP repository. It holds `index.yaml`, the chart `.tgz` files and `artifacthub-repo.yml`, published by `chart-release.yml`. `index.yaml` pins every chart to a **root-level URL with a content digest**, and the tarballs exist nowhere else in the repository (`**/*.tgz` is gitignored on source branches). Those files must keep being served from `/` byte for byte or `helm repo add zills https://j.zills.io/hmac-manager` breaks for everyone already using it.

The site is served at `j.zills.io`, the custom domain on the owner's user site, which Pages applies to this project site too; `jzills.github.io/hmac-manager/*` answers with a 301 to it. Helm follows the redirect, so repositories added under the old host keep working, but nothing new should be published under it. The host is set in two places that must agree: `baseURL` in `site/hugo.toml` and `PAGES_URL` in `chart-release.yml`, which also rewrites any `index.yaml` entry still on the old host (`LEGACY_PAGES_URL`) on each chart release.

**Jobs**:

#### `build`
1. Checks out the repository.
2. Installs Go via `go-version-file: site/go.mod` — the Hextra theme is a Hugo module, which is a Go module. `site/go.mod` is the only Go module in this repository, so the theme is isolated from the .NET and npm dependency graphs by construction. It is deliberately **not** in `dependabot.yml`; the theme is pinned on purpose.
3. Installs Hugo **extended** (pinned by `HUGO_VERSION`; Hextra requires the extended build).
4. `hugo --gc --minify` in `site/`.
5. **Asserts the stylesheets were built.** Hugo resolves the theme's CSS through `resources.Get`, which returns nothing when the module's assets are missing — and the build still *succeeds*, publishing an unstyled site. The step fails if `public/css/compiled/*.css` is absent or under 10 KB, or if the fingerprinted `hm-theme*.css` is missing.
6. Uploads `site/public` as an artifact (develop only).

#### `publish` (develop only, needs `build`)
1. Checks out with full history and downloads the artifact.
2. Adds a `gh-pages` worktree, records the sha256 of `index.yaml` and every `.tgz`, then `rsync -a --delete` the site in, **excluding** `index.yaml`, `*.tgz`, `artifacthub-repo.yml`, `.git` and `.nojekyll`. `--delete` prunes site pages that no longer exist; the excludes are what keep the chart repository intact.
3. Re-hashes those files and **fails the job** if any changed — the guard is against reality, not an assumption.
4. `touch .nojekyll` (Pages runs branch-served content through Jekyll otherwise, which drops underscore-prefixed paths).
5. Commits and pushes, skipping cleanly when nothing changed.

**Concurrency**: the `publish` job shares `concurrency: { group: gh-pages, queue: max }` with the `pages` job in `chart-release.yml`. Keep `queue: max` on both, and keep the group off the workflow as a whole: by default a newly queued job cancels the one already waiting, so a docs build could cancel a chart's publish. The workflow itself runs in a group per ref. Both do fetch/worktree/commit/push against the same branch, so without it they can interleave and one loses its commit.

**Branch protection**: consider requiring the `Build` check on `main` and `develop` alongside the existing five.

**Site generators**: `site/tools/gen-marks.py` writes `site/assets/hm-wordmark.svg`, `site/assets/hm-mark.svg` and the README's `assets/logo.svg`; `site/tools/gen-favicons.mjs` rasterizes the favicon set into `site/static/` through headless Chromium. Both are run **by hand** and their output committed — no build step invokes them, and CI installs neither toolchain. See `site/tools/README.md`.

---

### `codeql.yml` — Static Security Analysis

**File**: `.github/workflows/codeql.yml`

**Triggers**:
- Any pull request targeting `main` or `develop`.
- Weekly on Monday at midnight UTC (scheduled via cron: `0 0 * * 1`).

**Purpose**: Detect security vulnerabilities and code quality issues in C# using GitHub's CodeQL engine. Free for public repositories. Results appear in GitHub → Security → Code scanning alerts.

**Job**: `analyze`
1. Checks out the repository.
2. Initializes the CodeQL analyzer for the `csharp` language.
3. Installs .NET `8.0.x` and `10.0.x`.
4. Builds the library (`src/HmacManager/`) and the Redis package (`src/HmacManager.StackExchangeRedis/`) so CodeQL can trace the compiled output.
5. Runs the CodeQL analysis and uploads results to GitHub Security.

**Required permissions**: The job declares `security-events: write` so it can upload findings to the Security tab. No secrets required — this uses the built-in `GITHUB_TOKEN`.

---

### Dependabot — Automated Dependency Updates

**File**: `.github/dependabot.yml`

**Purpose**: Automatically open pull requests when dependencies are out of date, keeping the project current without manual monitoring. PRs raised by Dependabot go through the normal `pr.yml` validation before they can be merged.

**Update targets**:

| Ecosystem | Directory | Schedule |
|---|---|---|
| NuGet packages | `/test/*`, `/kubernetes/operator`, `/kubernetes/service`, `/samples/*/*` | Weekly, grouped (`test`, `kubeops`, `microsoft`) |
| GitHub Actions | `/` | Weekly |
| Docker | `/kubernetes/operator`, `/kubernetes/service` | Weekly |
| npm | `/client/lib` | Weekly |

The samples under `/samples` deliberately have no npm entry: their only dependency is a
`file:` link to `client/lib`, so there is nothing external to pin and no lockfile is
committed. `sample-builds` keeps them honest instead.

NuGet's `directory` is not recursive and there is no root solution, so the old single `/` entry matched no project and NuGet updates never ran; each project directory is listed instead. `src/` is excluded on purpose: a library's `PackageReference` is the floor its consumers are forced up to, so it is raised when the library needs it, not on a schedule. Security updates are not governed by `dependabot.yml` and still reach `src/`. GitHub Actions updates cover the action versions pinned across all workflow files (e.g., `actions/checkout`, `actions/setup-dotnet`, `supercharge/redis-github-action`).
