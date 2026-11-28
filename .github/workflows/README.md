# GitHub Actions Workflows for ControlR

This repository uses GitHub Actions to build, test, and deploy ControlR.

## Build Metadata

`build.yml` is the only workflow that knows what a build actually produced, so it writes that
down as `build_metadata.json` and uploads it as the `BuildMetadata` artifact. Every publishing
workflow reads the metadata instead of re-deriving version and prerelease state from the
payload, which is what keeps a build from being published under the wrong version or channel.

```json
{
  "version": "1.2.3.0",
  "prerelease": false,
  "serverRids": ["linux-x64", "linux-arm64"]
}
```

| Property     | Meaning                                                                    |
| ------------ | -------------------------------------------------------------------------- |
| `version`    | Numeric build version, without any prerelease suffix                       |
| `prerelease` | `true` when the build came from `build.yml` with the prerelease input       |
| `serverRids` | Runtime identifiers the build published, in build order                    |

`serverRids` is the authoritative list of what the build actually published, and it is what the
`server_runtime` input resolves to (one runtime, or two for `linux-multiarch`). The input itself
is not carried forward, so a consumer cannot disagree with the payload about what exists.

Consumers use the `.github/actions/get-build-metadata` composite action, which downloads the
artifact and exposes `version`, `prerelease`, `release_version` (`<version>-dev` for prerelease
builds), `server_rids`, and `primary_rid`. Pass `expected-rid` when a workflow only makes sense
for one runtime; the action then fails if the build did not produce it.

To carry a new property from the build to its consumers:

1. Add it to the `$Metadata` hashtable in the `Write Build Metadata` step of `build.yml`.
2. Add a matching output in `.github/actions/get-build-metadata/action.yml`.
3. Read it in the publishing workflow that needs it.

`Version.txt` is separate and stays numeric: it is served by the running server at
`/downloads/Version.txt`, so it is a runtime artifact rather than build metadata.

## Available Workflows

### build.yml - Build

The producer. Builds the server payloads for the requested runtimes, packs the NuGet
packages, and writes the `BuildMetadata` artifact. Every publishing workflow consumes the
output of one of these runs.

| Input                | Purpose                                                        |
| -------------------- | -------------------------------------------------------------- |
| `version`            | Version to build; defaults to the version resolved by `set-version` |
| `ref`                | Git ref to build from (reusable calls only)                    |
| `server_runtime`     | Runtime to build: `linux-multiarch`, `linux-x64`, `linux-arm64`, `win-x64` |
| `prerelease`         | Marks the build as a prerelease, which suffixes the release version with `-dev` |
| `build_nugets`       | Also pack and sign the NuGet packages                          |
| `run_tests`          | Run the test workflows first                                   |
| `use_local_storage`  | Store artifacts on the SCP host instead of on GitHub           |
| `use_self_hosted_runners` | Run on self-hosted runners instead of GitHub-hosted ones  |

### publish-*.yml - Publishing

Each publishing workflow takes a run ID (empty means "most recent successful build"). The
Docker, GitHub, ZIP and ACR publishers read their version and prerelease state from the
build metadata; `publish-nugets.yml` pushes the nupkg files, whose version and `-dev`
suffix were baked in at pack time by `build-sign-pack-nugets.yml`.

| Workflow             | Publishes                                                       |
| -------------------- | --------------------------------------------------------------- |
| `publish-github.yml` | A draft GitHub Release, tagged `v<version>` (`v<version>-dev` for prerelease builds) |
| `publish-docker.yml` | `bitbound/controlr` on Docker Hub, tagged with the derived channel and the version |
| `publish-nugets.yml` | The NuGet packages to NuGet.org                                  |
| `publish-zip.yml`    | A slot server ZIP to the sponsor's Azure blob container          |
| `publish-acr.yml`    | A slot container image to Azure Container Registry               |

These are also called by the two orchestrators:

- `publish-all.yml` (Production Release) - dispatch only. Runs `publish-docker`, then
  `publish-github` and `publish-nugets` for the same build run.
- `acr-build-and-publish.yml` (ACR Build and Publish) - dispatch only, driven by the
  Subscriber Portal. Validates the requested delivery format and runtime, calls `build.yml`,
  and then runs either `publish-acr` (container delivery) or `publish-zip` (ZIP delivery).

### Test and automation workflows

| Workflow                  | Purpose                                                       |
| ------------------------- | ------------------------------------------------------------- |
| `run-tests.yml`           | Called by `build.yml` when `run_tests` is set                 |
| `build-sign-pack-nugets.yml` | Called by `build.yml` when `build_nugets` is set           |
| `test.yml` (Tests)        | Unit tests on pull requests to `main`/`dev` and pushes to `main` |
| `ui-tests.yml` (UI Tests) | Playwright UI tests, dispatch only                             |
| `open-code-review.yml` (Open Code Review) | Reviews pull requests with Open Code Review and posts the findings to the PR as the bot app. Runs automatically where `OCR_REVIEW_ENABLED` is `true` and the repository is private, and can be dispatched by hand against any open pull request. |

### Open Code Review

`open-code-review.yml` calls the composite action published from
`alibaba/open-code-review`. The `uses:` reference and the `ocr_version` input are pinned
to the same release, so update them together. Dependabot tracks the `uses:` pin when the
`# vX.Y.Z` comment beside the commit SHA is kept. The action installs the CLI with a
global `npm install` on every run and refuses to start below v1.9.6, so the runner needs
Node.js and npm.

The review starts on `pull_request_target` and again on every push, on self-hosted Linux
runners so that it costs no hosted minutes. `checkpoint_range` makes each later run cover
only the commits since the previous run, and the marker for that lives in the sticky
summary comment, so `sticky_summary` has to stay on.

Findings are posted by the `bitbound-bot` GitHub App rather than `github-actions[bot]`.
The App token is minted with `actions/create-github-app-token@v3` from `BBB_CLIENT_ID`
and `BBB_PRIVATE_KEY` and handed to the action's `github_token` input, which is also why
the job grants `GITHUB_TOKEN` no write scope. `publish-github.yml` and
`sync-release-tag.yml` mint from the same App and are the reference for that step. The
installation needs Pull requests and Issues read and write, because inline comments go
through `pulls.createReview` and the summary through `issues.createComment`, plus
Contents read-only. The mint step requests exactly those three permissions, so the
review token inherits nothing else the installation may hold.

The automatic path requires `OCR_REVIEW_ENABLED` and a private repository, so the variable alone cannot turn it on somewhere it is not wanted. The manual path checks neither, because dispatching already needs write access to the repository and a copy elsewhere cannot get past the token mint without the App and LLM secrets.

Dispatching reviews one pull request by number. `base_ref` names the branch it targets and defaults to `dev`, `full_review` ignores the checkpoint marker and reviews from the merge-base, and `use_self_hosted_runners` matches the other dispatchable workflows while the automatic path stays pinned to the self-hosted Linux labels. The head SHA comes from `refs/pull/<n>/head` rather than from an input, so a push during the run cannot leave the review aimed at a commit that is no longer the head. Findings still post as pull request comments, so the branch needs an open pull request, and `workflow_dispatch` stays absent from the Actions page until the file reaches the default branch.

`review_concurrency`, `review_task_timeout`, `effort` and `max_tokens_budget` feed the action inputs behind the CLI's own flags, and an empty one leaves the action default in charge, so the automatic path is unaffected. Provider and model are not dispatch choices. The endpoint follows `llm_url` and the token, and both come from secrets. `llm_timeout` is a per-request bound of 1800 seconds inside the job's 120 minute ceiling.

`pull_request_target` runs the base branch's workflow with access to secrets, which is
normally unsafe for PRs from untrusted authors. The trust boundary here is repository
access plus a pinned action, not a fork check. Only people with access to the private
repository can open or push to a PR, and the SHA-pinned action checks out the base branch
and fetches the PR head only as git objects to diff against. It never materializes or
executes PR head code, so PR content cannot run with the job's secrets.

## Required Secrets and Variables

The full inventory lives in the Bitwarden secure note `controlr-github-secrets`, and
`Set-ControlrGitHubSecrets.ps1` (in the personal scripts folder) applies it to any repo with
`gh`. Naming scheme: `<PURPOSE>_<PROVIDER>_<DETAIL>`.

| Scope | Items |
| ----- | ----- |
| Repo secrets | `GH_VARIABLES_PAT`, `BBB_CLIENT_ID`, `BBB_PRIVATE_KEY`, `MACOS_SIGN_*`, `APPLE_NOTARIZE_*`, `DOCKER_USERNAME`, `DOCKER_PAT`, `OCR_LLM_URL`, `OCR_LLM_AUTH_TOKEN` |
| Repo variables | `CURRENT_VERSION`, `ARTIFACT_HOST`, `ARTIFACT_BASE_PATH`, `OCR_LLM_MODEL`, `OCR_REVIEW_ENABLED` |
| `production` / `development` envs | `CODESIGN_*` secrets, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `NUGET_USER`, `CODESIGN_DESCRIPTION_URL` variable |
| `portal-publish-dev` / `portal-publish-prod` envs | `PORTAL_PUBLISH_AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` secrets; `ACR_LOGIN_SERVER`, `SLOT_ZIP_STORAGE_ACCOUNT` variables |

`GH_VARIABLES_PAT` exists because `GITHUB_TOKEN` cannot write repository variables. The variables
REST endpoints require the "Variables" GitHub App permission, which the workflow `permissions:`
key cannot grant.

Azure-side, each Entra app used by these workflows carries one federated credential per OIDC
subject it must accept. Environment-scoped jobs authenticate as
`repo:<owner>/<repo>:environment:<env-name>`, so renaming a GitHub environment requires updating
the matching federated credential in Entra.

## GitHub Release Assets

When creating a GitHub Release, the following assets are included:

- `server-linux-amd64.zip`, `server-linux-arm64.zip`, `server-win-x64.zip`: server payloads, one
  per runtime in the build metadata that has a release archive
- `ControlR.Web.Server_internal.json`, `ControlR.Web.Server_v1.json`: API schemas
- `docker-compose.yml`: Docker Compose file

Releases are created as drafts. The release name and tag are `v<release_version>`, which carries
a `-dev` suffix for prerelease builds, and such builds are also marked as a prerelease on GitHub.

## Docker Images

Docker images are published to Docker Hub:

- `bitbound/controlr:dev` - Prerelease builds, whose version tag carries a `-dev` suffix
- `bitbound/controlr:latest` - Production version
- `bitbound/controlr:preview` - Manual preview-channel override; only reachable through a
  `workflow_dispatch` that picks `preview`. The auto-derived channel is `dev` for a
  prerelease build and `latest` for a stable one.
- `bitbound/controlr:[version]` - Specific version (`[version]-dev` for prerelease builds)
- `bitbound/controlr-relay:preview` - Preview relay server
- `bitbound/controlr-relay:latest` - Production relay server
- `bitbound/controlr-relay:[version]` - Specific version of relay server
