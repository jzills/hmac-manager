# Releasing

This project has six independently versioned artifacts, each with its own release pipeline. All releases follow Gitflow: work lands on `develop` via feature branches, gets stabilized on a release branch, merges into `main` **via a pull request**, and is tagged automatically at that merge commit.

Tagging is automated by `.github/workflows/tag.yml`: it fires whenever a PR whose head branch starts with `release/` is merged into `main`, extracts the artifact and version from the branch name (`.github/scripts/extract-version.sh`), and pushes the matching prefixed tag. That tag push — and the follow-up back-merge PR it opens into `develop` — use the **`RELEASE_PAT`** secret, not the built-in `GITHUB_TOKEN`: tags pushed with `GITHUB_TOKEN` are deliberately blocked from triggering the per-artifact release workflows, and a PR opened by `GITHUB_TOKEN` does not run checks without a manual approval. Merging into `main` with a direct `git push` (bypassing a PR) will **not** trigger a release — the merge must go through a PR for `tag.yml` to fire.

The back-merge into `develop` is fully automatic: `tag.yml` opens the PR and retries the merge until the `develop` ruleset accepts it. It leaves the PR for you only on a failed required check, a conflict, or after 30 minutes.

### Approving a release

Merging a release PR does not publish anything by itself. Every release pipeline's `publish` job runs in the `release` environment (GitHub → Settings → Environments), which requires approval from `jzills`. So the run tests, then waits at **Review deployments** until the release is approved. Approve it from the run page, or with `gh`:

```bash
RUN=$(gh run list --workflow redis-release.yml --limit 1 --json databaseId -q '.[0].databaseId')
ENV_ID=$(gh api repos/jzills/hmac-manager/environments/release -q .id)
gh api -X POST "repos/jzills/hmac-manager/actions/runs/$RUN/pending_deployments" \
  -F "environment_ids[]=$ENV_ID" -f state=approved -f comment="Release approved"
```

The environment only accepts runs for the six release tag patterns (`nuget/v*`, `redis/v*`, `npm/v*`, `service/v*`, `operator/v*`, `chart/v*`), so a branch run can't reach the publish jobs or their secrets.

Rejecting stops that run before anything is published, but the tag and the back-merge into `develop` have already happened. To release that version later, re-run the workflow and approve it. To abandon the version, delete the tag.

> **Do not use `gh pr merge --auto` on a freshly opened PR.** GitHub computes mergeability asynchronously, so for the first seconds of a PR's life the branch ruleset's required checks do not exist yet and the PR looks mergeable. Asking for an auto-merge in that window fails in one of two ways, both seen on 2026-08-14: GitHub enables auto-merge and drops it again seconds later because it has nothing to wait for, leaving the PR open with a green job; or `gh` decides the PR is mergeable now and merges immediately, which the ruleset rejects with `3 of 3 required status checks are expected`. Wait for the checks, then merge — which is what the examples below do.

## Artifacts and Tag Prefixes

| Artifact | Release branch | Tag format | Trigger |
|---|---|---|---|
| NuGet package | `release/vX.Y.Z` | `nuget/vX.Y.Z` | `.github/workflows/release.yml` |
| NuGet package (Redis nonce cache) | `release/redis/vX.Y.Z` | `redis/vX.Y.Z` | `.github/workflows/redis-release.yml` |
| Docker image (ext-authz service) | `release/service/vX.Y.Z` | `service/vX.Y.Z` | `.github/workflows/service-release.yml` |
| Docker image (policy operator) | `release/operator/vX.Y.Z` | `operator/vX.Y.Z` | `.github/workflows/operator-release.yml` |
| Helm chart | `release/chart/vX.Y.Z` | `chart/vX.Y.Z` | `.github/workflows/chart-release.yml` |
| npm package (TypeScript client) | `release/npm/vX.Y.Z` | `npm/vX.Y.Z` | `.github/workflows/npm-release.yml` |

Each pipeline also creates a **GitHub Release** for its tag (via
`.github/scripts/create-release.sh`): titled `HmacManager (<Kind>) vX.Y.Z`,
marked as the latest release, with install instructions and a changelog
auto-generated from the merged PRs since the previous release of the *same*
artifact. Releases are notes-only — the artifacts themselves live on nuget.org,
npmjs.com, Docker Hub, and GHCR / the gh-pages HTTP repo.

The published version always comes from the tag, not from any source file. Even so, each release branch must bump its own version file (`HmacManager.csproj`'s `<Version>` for NuGet, `HmacManager.StackExchangeRedis.csproj`'s `<Version>` for the Redis package, `HmacManager.Kubernetes.csproj`'s `<Version>` for the service, `HmacManager.Operator.csproj`'s `<Version>` for the operator, `Chart.yaml`'s `version` for the chart — see [Helm chart release](#helm-chart) for `appVersion` — and `version` in `client/lib/package.json` and `package-lock.json` for npm) so that:

- local/manual builds report the right version, and
- the release branch has a real commit to bring back into `develop`. If a release branch has no changes vs `develop` at merge time, `tag.yml`'s `merge-back` job fails loudly with an error telling you to bump the version — it does not silently skip.

Each release branch also adds the release's notes, `release-notes/<tag>.md` (for `nuget/v2.13.0`, `release-notes/nuget/v2.13.0.md`), in the same commit as the bump or the one after it. `create-release.sh` puts the file under a **Highlights** heading at the top of the GitHub release, and the site's [Releases page](https://j.zills.io/hmac-manager/releases/) shows it once the back-merge reaches `develop`. A release without the file still publishes, with only the install commands and the PR list. The `hm-release-notes` skill (`.claude/skills/`) holds the shape and the voice.

---

## NuGet Package

Covers changes to the core library under `src/HmacManager/`.

```bash
# 1. Cut a release branch from develop
git checkout develop && git pull origin develop
git checkout -b release/v2.7.0

# 2. Bump the version and stabilize (bug fixes, changelog, etc.)
#    Edit src/HmacManager/HmacManager.csproj: <Version>2.7.0</Version>
git commit -am "chore: bump version to 2.7.0"
git push origin release/v2.7.0

# 3. Open a PR release/v2.7.0 -> main and merge it once checks pass.
#    Merging the PR automatically:
#      - tags main as nuget/v2.7.0 (triggers release.yml: test, pack, publish)
#      - opens, waits for checks on, and merges a PR to back-merge release/v2.7.0 into develop
gh pr create --base main --head release/v2.7.0 --title "release: nuget v2.7.0" --fill
gh pr checks --watch --required --fail-fast
gh pr merge --merge

# 4. Once the back-merge PR has merged, delete the release branch
git push origin --delete release/v2.7.0
git branch -d release/v2.7.0
```

**Publishing:** Trusted Publishing, with no API key to rotate. The workflow exchanges GitHub's OIDC token for a one-hour NuGet key, which needs a nuget.org Trusted Publishing policy (repository owner `jzills`, repository `hmac-manager`, workflow `release.yml`, environment `release`) and the `NUGET_USER` secret. See [Secrets Checklist](#secrets-checklist) below.

---

## NuGet Package (Redis nonce cache) {#redis-package}

Covers changes to `src/HmacManager.StackExchangeRedis/`, published as [`HmacManager.StackExchangeRedis`](https://www.nuget.org/packages/HmacManager.StackExchangeRedis/).

**Release `HmacManager` first** whenever `src/HmacManager/` has changed since its last release. The package references `src/HmacManager` as a project, and packing turns that reference into a dependency on `HmacManager` at the version in `src/HmacManager/HmacManager.csproj`. If the package were published with the library ahead of that release, it would declare a dependency on an `HmacManager` that lacks code it calls. The `publish` job refuses to run in that state (`.github/scripts/check-core-released.sh`): it needs the `nuget/v` tag for that version to exist, and `src/HmacManager/` (its README aside) to be unchanged since. Changes to the package itself don't count.

```bash
# 1. Cut a release branch from develop
git checkout develop && git pull origin develop
git checkout -b release/redis/v1.0.0

# 2. Bump the version and stabilize
#    Edit src/HmacManager.StackExchangeRedis/HmacManager.StackExchangeRedis.csproj: <Version>1.0.0</Version>
git commit -am "chore: bump redis package version to 1.0.0"
git push origin release/redis/v1.0.0

# 3. Open a PR release/redis/v1.0.0 -> main and merge it once checks pass.
#    Merging the PR automatically:
#      - tags main as redis/v1.0.0 (triggers redis-release.yml: test, check, pack, publish)
#      - opens, waits for checks on, and merges a PR to back-merge release/redis/v1.0.0 into develop
gh pr create --base main --head release/redis/v1.0.0 --title "release: redis v1.0.0" --fill
gh pr checks --watch --required --fail-fast
gh pr merge --merge

# 4. Once the back-merge PR has merged, delete the release branch
git push origin --delete release/redis/v1.0.0
git branch -d release/redis/v1.0.0
```

The version is set from the tag through `-p:RedisPackageVersion`, not `-p:Version`. A `-p:` property is global: `Version` would reach the `HmacManager` project reference as well, and the package would declare a dependency on `HmacManager` at the package's own version number.

**Publishing:** Trusted Publishing, as for `HmacManager`. A policy names one workflow file, so this one needs its own: workflow `redis-release.yml`, the same owner, repository and `release` environment.

---

## Docker Image (ext-authz service) {#docker-image}

Covers changes to `kubernetes/service/`.

```bash
# 1. Cut a release branch from develop
git checkout develop && git pull origin develop
git checkout -b release/service/v1.2.0

# 2. Bump the version and stabilize
#    Edit kubernetes/service/HmacManager.Kubernetes.csproj: <Version>1.2.0</Version>
git commit -am "chore: bump service version to 1.2.0"
git push origin release/service/v1.2.0

# 3. Open a PR release/service/v1.2.0 -> main and merge it once checks pass.
#    Merging the PR automatically:
#      - tags main as service/v1.2.0 (triggers service-release.yml: test, build, push image)
#      - opens, waits for checks on, and merges a PR to back-merge release/service/v1.2.0 into develop
gh pr create --base main --head release/service/v1.2.0 --title "release: service v1.2.0" --fill
gh pr checks --watch --required --fail-fast
gh pr merge --merge

# 4. Once the back-merge PR has merged, delete the release branch
git push origin --delete release/service/v1.2.0
git branch -d release/service/v1.2.0
```

**Required secrets:** `DOCKERHUB_USERNAME`, `DOCKERHUB_TOKEN` (Settings → Secrets → Actions).

Builds multi-arch images (`linux/amd64`, `linux/arm64`) and pushes two tags:
- `your-username/hmac-manager:1.2.0`
- `your-username/hmac-manager:latest`

---

## Docker Image (policy operator) {#policy-operator}

Covers changes to `kubernetes/operator/` — the controller that reconciles `HmacPolicy` custom resources into the aggregate ConfigMap and Secret the verifier pods mount. Released independently of the ext-authz service image.

```bash
# 1. Cut a release branch from develop
git checkout develop && git pull origin develop
git checkout -b release/operator/v1.1.0

# 2. Bump the version and stabilize
#    Edit kubernetes/operator/HmacManager.Operator.csproj: <Version>1.1.0</Version>
git commit -am "chore: bump operator version to 1.1.0"
git push origin release/operator/v1.1.0

# 3. Open a PR release/operator/v1.1.0 -> main and merge it once checks pass.
#    Merging the PR automatically:
#      - tags main as operator/v1.1.0 (triggers operator-release.yml: test, build, push image)
#      - opens, waits for checks on, and merges a PR to back-merge release/operator/v1.1.0 into develop
gh pr create --base main --head release/operator/v1.1.0 --title "release: operator v1.1.0" --fill
gh pr checks --watch --required --fail-fast
gh pr merge --merge

# 4. Once the back-merge PR has merged, delete the release branch
git push origin --delete release/operator/v1.1.0
git branch -d release/operator/v1.1.0
```

**Required secrets:** `DOCKERHUB_USERNAME`, `DOCKERHUB_TOKEN` (Settings → Secrets → Actions).

Builds multi-arch images (`linux/amd64`, `linux/arm64`) and pushes two tags:
- `your-username/hmac-manager-operator:1.1.0`
- `your-username/hmac-manager-operator:latest`

The chart deploys this image via `operator.image.repository` / `operator.image.tag`; bump those in `values.yaml` (and cut a chart release) when you want a new operator version rolled out by `helm upgrade`.

---

## Helm Chart {#helm-chart}

Covers changes to `kubernetes/chart/`.

### When to update `appVersion`

`Chart.yaml` contains two version fields:

- `version` — the chart version; bump when templates or values change
- `appVersion` — the service version the chart is for, shown as a label and by `helm list`; it does not choose an image

The images come from `image.tag` and `operator.image.tag` in `values.yaml`.

If the chart should deploy a new service or operator version, update its tag in `values.yaml` on the release branch before merging, and `appVersion` along with `image.tag`.

```bash
# 1. Cut a release branch from develop
git checkout develop && git pull origin develop
git checkout -b release/chart/v1.5.0

# 2. Bump the chart version (and the image tags and appVersion if targeting new images)
#    Edit kubernetes/chart/Chart.yaml: version: "1.5.0", and values.yaml if an image changes
git commit -am "chore: bump chart version to 1.5.0"
git push origin release/chart/v1.5.0

# 3. Open a PR release/chart/v1.5.0 -> main and merge it once checks pass.
#    Merging the PR automatically:
#      - tags main as chart/v1.5.0 (triggers chart-release.yml: package, push to GHCR + Pages)
#      - opens, waits for checks on, and merges a PR to back-merge release/chart/v1.5.0 into develop
gh pr create --base main --head release/chart/v1.5.0 --title "release: chart v1.5.0" --fill
gh pr checks --watch --required --fail-fast
gh pr merge --merge

# 4. Once the back-merge PR has merged, delete the release branch
git push origin --delete release/chart/v1.5.0
git branch -d release/chart/v1.5.0
```

The chart is published two ways from the same `chart/vX.Y.Z` tag:

- **HTTP repo** on GitHub Pages (via `helm/chart-releaser-action`) — the conventional `helm repo add` experience and the source Artifact Hub indexes.
- **OCI artifact** on GHCR — for users who prefer pulling charts from the same registry as images.

Install via the HTTP repo:

```bash
helm repo add zills https://j.zills.io/hmac-manager
helm repo update
helm install hmac-manager zills/hmac-manager --version 1.5.0
```

Or via OCI:

```bash
helm install hmac-manager oci://ghcr.io/jzills/charts/hmac-manager --version 1.5.0
```

> **One-time setup for the HTTP repo:** create an empty `gh-pages` branch and enable
> GitHub Pages for it (Settings → Pages → Branch: `gh-pages`, folder `/`). The
> `pages` job in `chart-release.yml` then publishes `index.yaml`, the packaged
> chart, and `artifacthub-repo.yml` to the Pages root on each chart release.
> Point Artifact Hub at `https://j.zills.io/hmac-manager`; because the repo
> metadata file is served at the root, the Verified Publisher badge works with no
> extra OCI metadata push.
>
> The host is `PAGES_URL` in `chart-release.yml`, and must match `baseURL` in
> `site/hugo.toml`. If the Pages domain changes again, change both, add the old
> host as `LEGACY_PAGES_URL` so the next chart release rewrites `index.yaml`, and
> update the repository URL in Artifact Hub's control panel by hand.

---

## NPM Package (TypeScript client) {#npm-package}

Covers changes to the TypeScript client library under `client/lib/`.

```bash
# 1. Cut a release branch from develop
git checkout develop && git pull origin develop
git checkout -b release/npm/v2.7.0

# 2. Bump the version and stabilize
#    Sets the version in both client/lib/package.json and client/lib/package-lock.json
(cd client/lib && npm version 2.7.0 --no-git-tag-version)
git commit -am "chore: bump npm client version to 2.7.0"
git push origin release/npm/v2.7.0

# 3. Open a PR release/npm/v2.7.0 -> main and merge it once checks pass.
#    Merging the PR automatically:
#      - tags main as npm/v2.7.0 (triggers npm-release.yml: test, build, publish)
#      - opens, waits for checks on, and merges a PR to back-merge release/npm/v2.7.0 into develop
gh pr create --base main --head release/npm/v2.7.0 --title "release: npm v2.7.0" --fill
gh pr checks --watch --required --fail-fast
gh pr merge --merge

# 4. Once the back-merge PR has merged, delete the release branch
git push origin --delete release/npm/v2.7.0
git branch -d release/npm/v2.7.0
```

The pipeline sets the published version from the tag (`npm version --no-git-tag-version`), builds with Vite, and publishes to npmjs.com as [`hmac-manager`](https://www.npmjs.com/package/hmac-manager). Publishing is idempotent: if the version already exists on the registry, the publish step skips instead of failing.

### Trusted Publishing {#npm-trusted-publishing}

The pipeline publishes without a token: npm exchanges GitHub's OIDC token for a credential of its own.
Set it up once, on npmjs.com → `hmac-manager` → **Settings** → **Trusted publisher** → **GitHub Actions**. Every field is case-sensitive:

| Field | Value |
|---|---|
| Organization or user | `jzills` |
| Repository | `hmac-manager` |
| Workflow filename | `npm-release.yml` |
| Environment name | `release` |
| Allowed actions | Select `npm publish`; it is not selected by default |

Do this just before you approve a release: a new trusted publisher expires unless its first publish succeeds within two days.
npm does not check the values when you save them. If one is wrong, the publish fails with `E404` or `ENEEDAUTH` and publishes nothing, so correct it by deleting and recreating the trusted publisher, then re-run the failed job.

After the first successful publish, select **Require two-factor authentication and disallow tokens** under **Publishing access**, and revoke any npm token that is left.

---

## Releasing Multiple Artifacts Together

When the Redis package needs a change in `src/`, release `HmacManager` first and the Redis package after its back-merge has landed in `develop` — see [NuGet Package (Redis nonce cache)](#redis-package).

When a service change also requires chart changes (e.g., new env var in values.yaml), release them in order:

1. **Service first** — merge `release/service/vX.Y.Z` → `main`, tag `service/vX.Y.Z`. Do the same for the operator if it changed.
2. **Chart second** — on the chart release branch, update `image.tag` and `appVersion` to match the service and `operator.image.tag` to match the operator, merge → `main`, tag `chart/vX.Y.Z`

No check catches a tag you forget: the chart publishes and deploys the old image.
This order ensures each Docker image exists on Docker Hub before the chart that references it is published.

---

## Secrets Checklist

| Secret | Used by | Where to obtain |
|---|---|---|
| `NUGET_USER` | `release.yml`, `redis-release.yml` | Your nuget.org profile name, not your email. The push itself uses Trusted Publishing: nuget.org → your account → Trusted Publishing, one policy per workflow file, environment `release`. No API key is stored. |
| `DOCKERHUB_USERNAME` | `service-release.yml`, `operator-release.yml` | Your Docker Hub username |
| `DOCKERHUB_TOKEN` | `service-release.yml`, `operator-release.yml` | Docker Hub → Account Settings → Security → Access Tokens |
| `RELEASE_PAT` | `tag.yml` | GitHub → Settings → Developer settings → Personal access tokens. Needs `repo` scope (Contents: write to push release tags, Pull requests: write to open and merge the back-merge PR). Required because `GITHUB_TOKEN` cannot trigger the per-artifact release workflows via a tag push, and a PR it opens does not run checks without a manual approval — which `tag.yml` waits on. |

GHCR (Helm chart) uses the built-in `GITHUB_TOKEN` — no additional secret required. npm uses [Trusted Publishing](#npm-trusted-publishing) and needs no secret either.
