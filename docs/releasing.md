# Releasing

A release is a git tag `vX.Y.Z`. The workflow [`release.yml`](https://github.com/mahach666/NetIntelligentChat/blob/main/.github/workflows/release.yml) does the rest: it builds, tests, packs, creates a GitHub Release and publishes the packages to nuget.org.

## Versioning

One version for all five packages, `<Version>` in `Directory.Build.props` (semantic versioning: `MAJOR.MINOR.PATCH`, optionally with a pre-release suffix such as `-beta.1`). The tag must be exactly `v` plus that version, otherwise the workflow stops. The public API is the host API of the Wpf package and the public types of Core; a change that breaks a host is a major change (while the version is `0.x`, a minor change).

## Steps

1. Update `CHANGELOG.md`: move the entries from **Unreleased** into a new section `## [X.Y.Z] - YYYY-MM-DD`. The section becomes the text of the GitHub release; without it the workflow fails.
2. Set `<Version>` in `Directory.Build.props`.
3. Commit, push, wait for the CI to turn green.
4. Tag and push the tag:
   ```powershell
   git tag -a vX.Y.Z -m "NetIntelligentChat X.Y.Z"
   git push origin vX.Y.Z
   ```
5. The workflow's **release** job runs (Windows): version check, build, tests, UI snapshots, five packages, the bridge zip, `SHA256SUMS.txt`, the GitHub Release.
6. The **nuget** job then starts by itself: the `nuget` environment has no required reviewers, so a pushed tag is all it takes. The job downloads the packages from the release, checks their checksums, signs in to nuget.org without a stored secret and pushes them, then waits until every package is visible in the nuget.org index. A version on nuget.org cannot be deleted or replaced, only unlisted, so tag only a commit you are sure about.

If anything fails after the GitHub Release exists (for example nuget.org refused the push), run **Actions → Release → Run workflow** and type the tag: only the nuget job runs, with the packages of that release.

## One-time setup

### nuget.org (Trusted Publishing, no API key to store)

1. Sign in to nuget.org and open your name → **Trusted Publishing**.
2. Add a policy:
   - **Policy owner**: your account.
   - **Repository Owner**: `mahach666` (the account or organization that holds the repository; change it after a move to an organization).
   - **Repository**: `NetIntelligentChat`.
   - **Workflow File**: `release.yml`.
   - **Environment**: `nuget`.
   - **Scopes**: new packages and new versions, with the package pattern `NetIntelligentChat.*`.
3. Optional but recommended: request a reservation of the ID prefix `NetIntelligentChat.` (see Microsoft's page *Reserve a package ID prefix*) so that nobody else can publish under that name.

A policy for a private repository is first active for seven days and becomes permanent after the first successful publish; this repository is public.

The workflow reads the nuget.org user name from `user:` in `release.yml` (the profile name, not the e-mail address).

### GitHub

1. Settings → **Environments**: the `nuget` environment exists (the nuget job names it) and has no required reviewers, so tags publish without a click. If you want a gate before packages leave for nuget.org, add **Required reviewers** (yourself) there: the job then waits until you press **Review deployments → Approve** in the run.
2. If the repository moves to an organization, update the policy on nuget.org and the `user:` line if the publishing account changes.

### The first version of a new package ID

Trusted Publishing can publish a new package when the policy's scope allows new packages. If nuget.org refuses the very first push of an ID, push that first version once by hand with an API key of the same account (scope: push new packages, glob `NetIntelligentChat.*`, short expiry) and delete the key afterwards; the policy takes over from the next version:

```powershell
dotnet nuget push artifacts\NetIntelligentChat.Core.X.Y.Z.nupkg --source https://api.nuget.org/v3/index.json --api-key <key>
```

## What a release holds

| File | What it is |
|---|---|
| `NetIntelligentChat.Core.X.Y.Z.nupkg` / `.snupkg` | The core and its symbols |
| `NetIntelligentChat.Wpf.X.Y.Z.nupkg` / `.snupkg` | The windows (`net48`, `net8.0-windows`) and its symbols |
| `NetIntelligentChat.Sources.X.Y.Z.nupkg` | The chat as sources |
| `NetIntelligentChat.Parquet.X.Y.Z.nupkg` / `.snupkg` | Paged Parquet tables and its symbols |
| `NetIntelligentChat.Contracts.X.Y.Z.nupkg` | The contract sources for modules that give their tools to the chat |
| `nic-bridge-X.Y.Z.zip` | The bridge for external engines (`nic-bridge.exe` and its files) |
| `SHA256SUMS.txt` | Checksums of everything above |

## Checking a package before the release

```powershell
dotnet pack src/NetIntelligentChat.Core    -c Release -o artifacts
dotnet pack src/NetIntelligentChat.Wpf     -c Release -o artifacts
dotnet pack src/NetIntelligentChat.Sources -c Release -o artifacts
dotnet pack src/NetIntelligentChat.Contracts -c Release -o artifacts
dotnet build tests/PackageConsumer/BinaryConsumer  -c Release -p:PackageFeed=$PWD/artifacts
dotnet build tests/PackageConsumer/SourcesConsumer -c Release -p:PackageFeed=$PWD/artifacts
dotnet run --project tests/PackageConsumer/ContractsConsumer -c Release -p:PackageFeed=$PWD/artifacts
```

CI does the same on every push. Pack the Wpf package on Windows: the `net8.0-windows` part needs the Windows Desktop SDK.
