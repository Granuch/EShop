# CI/CD Workflow

What runs on GitHub for this repository, what each check proves, how a merge reaches the home server, and how to
reproduce the checks locally.

In short: every push and pull request runs the checks. A push to `master` that passes them also publishes the images
and the rendered Kubernetes manifests to GHCR, then moves the `production` tag, and Flux on the server applies it
within about a minute. GitHub never connects to the server; the server pulls.

---

## Workflows at a Glance

| Workflow | File | Runs on | Time |
|---|---|---|---|
| CI | `.github/workflows/ci.yml` | every push to `master`, `feature/**` and `bug/**`, and pull requests into `master` | ~5 min (+ publish on `master`) |
| Rollback | `.github/workflows/rollback.yml` | manual dispatch | ~1 min |
| Docker Smoke | `.github/workflows/docker-smoke.yml` | push to `master`, nightly at 03:00 UTC, manual dispatch | ~5 min |
| Dependabot | `.github/dependabot.yml` | weekly | n/a |
| Dependabot auto-merge | `.github/workflows/dependabot-auto-merge.yml` | Dependabot pull requests | seconds |
| CI catch-up | `.github/workflows/ci-catch-up.yml` | twice an hour, manual dispatch | seconds |
| SonarCloud | `.github/workflows/sonarcloud.yml` | manual dispatch only | informational only, not a merge criterion |

Every workflow runs on `ubuntu-24.04`, pinned so a runner-image change is a deliberate edit. The `GITHUB_TOKEN` is
read-only (`permissions: contents: read`) except in the jobs that publish to GHCR, which add `packages: write`
themselves. CI cancels an older run of the same branch.

Every action is pinned to a full commit SHA with its release in a comment (`actions/checkout@<sha> # v7.0.1`), because
a tag can be moved and a SHA cannot. Dependabot bumps both. The lint and scan tools run as pinned `docker run` images
(`rhysd/actionlint`, `hadolint/hadolint`, `aquasec/trivy`), which Dependabot does not see, so bump those by hand.

### Branch rules on `master`

`master` is guarded by the repository ruleset named `master` (there is no classic branch protection any more). A pull
request can merge only when the thirteen CI checks pass:
- `build-test`, `lint`, `compose-validate`, `manifests` and `ui`;
- the eight `docker-build (<service>)` matrix jobs (the seven services and `ui`).

The ruleset also allows squash merges only, keeps history linear, blocks force pushes and deletion, requires every
review conversation to be resolved. It requires no review, so a collaborator merges on green CI.
Admins can bypass it. Adding, removing or renaming a CI job or a `docker-build` matrix entry means updating the
required checks in the ruleset too. A required check that no longer runs stays "Expected" and blocks every merge.

```bash
gh api repos/Granuch/EShop/rules/branches/master \
  --jq '.[] | select(.type=="required_status_checks") | [.parameters.required_status_checks[].context]'
```

Every other repository setting (Actions permissions, security features, environments) is described, with the
commands to check it, in [repository-settings.md](repository-settings.md).

---

## CI (`ci.yml`)

Six check jobs run in parallel, each failing for its own reason. On a push to `master`, two delivery jobs follow
once all of them pass (see [Delivery](#delivery-publish-and-deploy)).

### build-test

Restores, builds and tests `EShop.slnx` in Release, with the NuGet package cache keyed on every `.csproj`.

- The suite includes Testcontainers fixtures (PostgreSQL, Redis). The runner provides Docker, so no setup is needed.
- The `StripeSandboxTests` call the real Stripe sandbox with the `STRIPE_SANDBOX_SECRET_KEY` repository secret. For
  pushes and same-repository pull requests, `STRIPE_SANDBOX_REQUIRED=true` makes a missing key fail the run instead
  of skipping the tests. GitHub gives Dependabot and fork pull requests no secrets, so there the tests skip.
- The test results (`.trx`) are uploaded as the `ci-test-results` artifact.

### lint

- **actionlint** checks every workflow, including the shell in each `run:` block (shellcheck).
- **hadolint** checks the seven service Dockerfiles and `ui/Dockerfile` with `.hadolint.yaml`. A finding at any level, info included, fails.
- **`.github/scripts/check-env-example.sh`** fails if `.env.example` holds anything that looks like a real secret.
  Every key named `*PASSWORD`, `*SECRET`, `*API_KEY` or `*_KEY` must be empty or a `CHANGE_ME`/`REPLACE_ME`
  placeholder, apart from two documented local defaults. Stripe-shaped credentials are refused under any key.

Each step runs even when an earlier one failed, so one run reports every problem.

### compose-validate

`.github/scripts/ci-env.sh` builds an env file from `.env.example`, replacing each `CHANGE_ME` value with a random one and
filling in a fresh key pair for access tokens.
`.github/scripts/compose-validate.sh` then renders these combinations and fails on an error **or a warning**:

- infrastructure only;
- `sandbox`;
- `sandbox` + `monitoring`;
- `sandbox` + `stripe`;
- `development`;
- `production` + `monitoring` with the production override;
- `sandbox` + `monitoring` with the public override.

An unset variable renders as an empty string, so a warning is treated as a failure. This means **a new `${VAR:?…}` in a
compose file needs a matching line in `.env.example`**; no workflow edit is needed.

For `sandbox` and `production` it then runs `.github/scripts/check_jwt_keys.py` on the rendered settings: every component
has the same public keys, only Identity has the private one, and the two halves belong together.

A second step, `.github/scripts/otel-config-validate.sh`, runs the collector's own `validate` command on
`infrastructure/otel-collector/otel-collector-config.yml` once for every `otel/opentelemetry-collector-contrib` tag
pinned in `docker-compose.yml` or `deploy/`. compose and `deploy/` share that one file, and collector minors remove
config keys: 0.167 rejects `resource_to_telemetry_conversion`, so Dependabot's bump from 0.165 (#162) would have
crash-looped the production collector. CI never starts the collector, so this step is the only place such a break
shows up before a deploy.

### manifests

Runs `deploy/validate.sh` on the Kubernetes manifests in `deploy/` (see [deploy/README.md](../../deploy/README.md)):
- both overlays (`server`, `local`) must render with kustomize;
- every object must match its Kubernetes schema, or its CRD schema for cert-manager and Traefik objects (kubeconform);
- the committed server Secret must still be SOPS-encrypted, so a decrypted copy cannot be merged by mistake;
- every workload needs a pinned image, a memory limit and (except jobs and the Stripe listener) a readiness probe;
- the keys of access tokens go where they belong (`check_jwt_keys.py`, as for Compose). The server's private key is
  encrypted, so there it checks only that the entry exists once Identity is set to sign with it.

kustomize and kubeconform are downloaded as release binaries pinned by version and SHA-256.

### ui

Checks the Next.js storefront in `ui/` with the Node version its Dockerfile uses: `npm ci` (fails when
`package-lock.json` no longer matches `package.json`), `npm run lint` (errors fail, warnings are reported), `next
typegen` then `tsc --noEmit` (the generated route types are needed on a clean checkout), and `npm run build`. `ui/` has no tests, so this is the only gate for frontend changes.

### docker-build

Builds each of the seven service images and the `ui` image in its own matrix job. On a push to `master` each job also
pushes its image to GHCR as `ghcr.io/granuch/eshop-<service>`, tagged `sha-<commit>` (what deployments use, never
moved) and `master` (the latest build). The push reuses the build's layers, so it adds seconds.

Each job builds with a GitHub Actions build cache per image, then runs Trivy on the image for HIGH and CRITICAL
vulnerabilities, **report-only**:
- The base image (Ubuntu 24.04) had no findings on the first run.
- The one HIGH it reports is `Microsoft.OpenApi` 2.0.0. The build reports the same package as `NU1903`, and it is left
  for a dependency update.

### Delivery: publish and deploy

Only on a push to `master`, after every check job above has passed:

1. **`publish`** renders `deploy/overlays/server` with every image pinned to `sha-<commit>` (`deploy/render.sh`),
   checks that each of those images exists in GHCR, and pushes the result with `flux push artifact` as the OCI
   artifact `ghcr.io/granuch/eshop-deploy:sha-<commit>`. It holds `infra/` (the rendered infrastructure plus the
   SOPS-encrypted Secret, copied as it is) and `apps/`. Nothing on the server changes yet.
2. **`deploy`** runs in the `production` environment (only `master` may use it) and runs
   `flux tag artifact … --tag production`. The environment has no required reviewer, so every green merge is
   deployed; to gate deployments by hand, add a reviewer to it (the run then waits at "Review deployments").
   Flux on the server polls that tag every minute, decrypts the Secret with its own age key, applies `infra/`,
   then `apps/`, and waits for the workloads to become ready.

Two deployments never run at once (`concurrency: deploy-production`), and a newer push to `master` cancels an older
run that has not finished. How to gate deployments by hand again is in
[repository-settings.md](repository-settings.md#environments).

GHCR holds the images (`eshop-<service>`) and the artifact (`eshop-deploy`) as packages of the owner's account. The
server pulls them without credentials, so the packages must be **public** (Package settings → Change visibility);
this is a one-time step per package, done in the web UI.

---

## Rollback (`rollback.yml`)

`gh workflow run Rollback -f commit=<full SHA>` points `production` back at an earlier commit that CI published. It
runs in the same environment, and Flux applies it within a minute. Database migrations are not reverted, so
roll back only to a commit whose code works with the current schema. To find candidates:
`gh run list --workflow CI --branch master --status success --json headSha,displayTitle`.

---

## Docker Smoke (`docker-smoke.yml`)

Brings the whole stack up the way a developer would, from a cold start, and uses it:

1. `ci-env.sh` builds the env file. Notification is forced onto Mailpit through shell variables, and every trace is
   sampled.
2. `docker compose build`, then `up -d --wait` for the `sandbox` and `monitoring` profiles.
3. `.github/scripts/smoke_e2e.py` drives the whole flow through the gateway:
   - an anonymous request to a protected route gets 401;
   - register, find the confirmation email in Mailpit, check that login is refused before confirming, then confirm and
     log in;
   - add to the basket and check out; the order appears;
   - the admin settles the payment offline; the order becomes Paid, then Shipped and Delivered;
   - the customer's emails arrive;
   - every one of the seven services exported spans to Jaeger under its own name.
4. `.github/scripts/collect-logs.sh` saves every container's log, state, restart count and a `docker stats` snapshot.
5. `.github/scripts/scan_logs.py` fails the run on any `ERR`/`FTL` log entry that
   `.github/scripts/smoke-log-allowlist.txt` does not explain, and on any restarted, stopped or unhealthy container.
6. The logs are uploaded as the `docker-smoke-logs` artifact, and `down -v` runs, both always.

**Adding to the allowlist:** add one narrow regular expression, with a comment above it saying why the entry is
expected. Never loosen an existing pattern: an unrelated error from the same logger must still fail the run.

Run it on a branch with `gh workflow run "Docker Smoke" --ref <branch>`.

---

## SonarCloud (`sonarcloud.yml`)

SonarCloud analysis runs **only on demand**: `gh workflow run SonarCloud --ref <branch>`. It builds the solution under
the SonarScanner for .NET and uploads the result to the `Granuch_EShop` project on sonarcloud.io. Its quality gate
is not a merge criterion. The default gate cannot be customised on this plan and fails on almost every change, so the
workflow never waits for it and never fails on it.

It needs two settings on sonarcloud.io:
- Automatic Analysis switched **off** for the project (Administration > Analysis Method). With it on, SonarCloud posts
  a check on every pull request and rejects a CI analysis.
- A user token stored as the `SONAR_TOKEN` repository secret (`gh secret set SONAR_TOKEN`). Without it the workflow
  stops at its first step and says so.

---

## Dependabot (`dependabot.yml`)

Weekly, for five ecosystems:
- **NuGet**: grouped by version family (`dotnet-platform`, `messaging`, `cqrs`, `opentelemetry`, `testing`, …), so
  packages that must move together, such as ASP.NET Core, EF Core, `Microsoft.Extensions.*` and Npgsql EF, arrive in
  one pull request.
- **GitHub Actions**: one `actions` group; updates SHA pins together with their comments.
- **Docker**: the base images of the seven service Dockerfiles and `ui/Dockerfile`.
- **Docker Compose**: the image tags in `docker-compose.yml` and its override files (nginx, certbot and the DuckDNS
  updater in `docker-compose.override.selfhost.yml` included); major versions are ignored.
- **Kubernetes manifests** (the `docker` ecosystem again, for the folders of `deploy/` that name third-party images).
  The versions repeat those of `docker-compose.yml`, so a bump usually arrives as two pull requests; merge both.
- **npm** for `ui/`: one weekly `ui` group. Security fixes still arrive at once, as their own pull requests.

Major versions are ignored everywhere except GitHub Actions: a new .NET, Node or Postgres major is an upgrade to plan,
not a bump to merge.

### Automatic merging

`dependabot-auto-merge.yml` turns on GitHub's auto-merge for a Dependabot pull request when the update is low-risk:
- a **patch** update in any ecosystem;
- a **minor** update of a NuGet package or a GitHub Action.

Minor updates of npm packages (`ui/` has no tests, so a green build proves little) and of container images (compose and
`deploy/`: CI never runs them, so a broken Grafana or OTel collector would only show in production) wait for a person.
On 2026-11-18 one auto-merged pull request moved Grafana 11.2 → 11.6, the OTel collector 0.146 → 0.165 and the Stripe CLI
1.19 → 1.55 at once, which is why images were taken out.

Auto-merge merges only after every required check of the `master` ruleset passes, so a bump that breaks the build, a
test or an image stays open for a person to look at.
Major updates are left for a person too. The job runs only when Dependabot both opened the pull request and pushed
its latest commit, so a commit someone else adds to a Dependabot branch is never merged automatically.

**An auto-merged update is deployed like any other master commit, but not at once.** Auto-merge lands it with the
workflow token, and GitHub starts no workflow for a push made with that token, so no CI run, no publish and no
deploy follow the merge. `ci-catch-up.yml` runs twice an hour, finds a newest `master` commit with no (uncancelled)
CI run, and starts CI for it through `workflow_dispatch`, which that rule does not block; `ci.yml` treats a dispatch on
`master` like a push. To deploy such a commit at once: `gh workflow run ci.yml --ref master`.

Dependabot pull requests get no repository secrets, so CI skips the Stripe sandbox tests there; the next push to
`master` runs them.

Dependabot reads its configuration from `master` only, so a change to `dependabot.yml` takes effect once merged.
Validate it first:

```bash
python -m check_jsonschema --schemafile https://www.schemastore.org/dependabot-2.0.json .github/dependabot.yml
```

---

## Reproducing CI Locally

```bash
# lint: workflows and Dockerfiles, the same images CI uses
docker run --rm -v "$PWD:/repo" -w /repo rhysd/actionlint:1.7.12
for f in src/ApiGateways/*/Dockerfile src/Services/*/*.API/Dockerfile ui/Dockerfile; do
  docker run --rm -i -v "$PWD/.hadolint.yaml:/.config/hadolint.yaml:ro" hadolint/hadolint:v2.15.1 \
    hadolint --config /.config/hadolint.yaml - < "$f"
done
bash .github/scripts/check-env-example.sh

# compose-validate
bash .github/scripts/ci-env.sh /tmp/ci.env && bash .github/scripts/compose-validate.sh /tmp/ci.env
bash .github/scripts/otel-config-validate.sh

# manifests (kubeconform and a kustomize on PATH, Python 3 with PyYAML)
bash deploy/validate.sh

# ui (from ui/, with Node 24)
npm ci && npm run lint && npx next typegen && npx tsc --noEmit && npm run build

# build-test (unset any ambient JWT variables, or you are testing your shell rather than the repo)
env -u JwtSettings__SecretKey -u JWT_SIGNING_KEY dotnet test EShop.slnx -c Release

# Docker Smoke's checks, against your own running stack
python .github/scripts/smoke_e2e.py
bash .github/scripts/collect-logs.sh smoke-logs
python .github/scripts/scan_logs.py smoke-logs .github/scripts/smoke-log-allowlist.txt
```

On Windows with Git Bash, prefix the `docker run` lines with `MSYS_NO_PATHCONV=1` and use `$(pwd -W)` instead of
`$PWD`.

Do not run the full smoke workflow locally with a generated env file. Compose uses fixed volume and container names
(`eshop-*`), so it would reuse your local data volumes, and its `down -v` would delete them.

---

## Changing a Workflow

- Run actionlint before pushing.
- Prove that a new check fails for the right reason. Push the deliberate breaks to a throwaway branch
  (`feature/<topic>-falsify`), since CI runs on every `feature/**` push. Put each break in a different job, read which
  jobs went red, then delete the branch. Nothing needs reverting in the real history.
- `gh run list --commit <sha>` needs the full 40-character SHA. A run can take 20 s or more to appear after a push.
- Pull requests run the workflow file from their merge commit, so a workflow change on a branch takes effect for that
  pull request before it reaches `master`.

---

## Related Documents

- [Docker Setup](../02-getting-started/docker-setup.md)
- [Code Review Process](code-review-process.md)

---

**Last Updated**: 2026-09-28
