# Releasing

This describes `.github/workflows/release.yml`, which covers AGW-OSS-001 (tags, notes, artifacts),
AGW-SEC-006 (signed image with provenance) and AGW-SEC-007 (SBOM published with the release).

Status: the project is alpha. The workflow has been linted with `actionlint` and its shell steps were
run offline against sample files. It has not run on GitHub Actions, and no image has been published.

## What a release publishes

For a tag `vX.Y.Z` (or `vX.Y.Z-prerelease`) on a commit reachable from `origin/main`:

- A GitHub Release. Its notes are the `## [X.Y.Z]` section of `CHANGELOG.md`. The CycloneDX 1.5 SBOM
  is attached as an asset.
- A container image `ghcr.io/<owner>/m365-agent-gateway:X.Y.Z`, linux/amd64 only. It is pushed by digest.
  No `latest` tag is pushed.
- A keyless cosign signature on the image digest, a SLSA build provenance attestation, and a CycloneDX
  SBOM attestation. Signing uses the workflow's GitHub OIDC identity. No signing key is stored.

## Dry run and real release

| Trigger | Mode |
|---|---|
| Manual dispatch, `dry_run` left at `true` (default) | Runs from any ref. Checks version and CHANGELOG, generates the SBOM, builds the image and runs the `/health/ready` smoke test. Nothing is pushed, signed or published. |
| Manual dispatch, `dry_run` set to `false` | Real release. Only accepted when the run is on a version tag. |
| Push of a tag matching `v*.*.*` | Real release. |

Real releases run the `publish-image` and `release` jobs, which use the `release` environment and wait
for approval.

## Before tagging

1. Confirm the CI and Security workflows pass on `main`.
2. In one commit, set the new version and move the `[Unreleased]` entries under
   `## [X.Y.Z] - YYYY-MM-DD` in `CHANGELOG.md`. The release workflow checks these and fails on mismatch:
   - `Directory.Build.props` `<Version>`. The workflow reads this file.
   - `deploy/helm/m365-agent-gateway/Chart.yaml` `version` and `appVersion`.
   - `deploy/helm/m365-agent-gateway/values.yaml` `image.tag`.
   - `scripts/verify-sbom.mjs` reads the version from `Directory.Build.props` (through
     `scripts/lib/build-version.mjs`), so it needs no edit. The `sbom` job fails if the generated SBOM
     names a different version from the tag.
3. Update the remaining hard-coded copies by hand. The workflow does not check them. Run
   `git grep -n '<previous version>'` and review each hit. At commit `ac1d443` the string appears in
   27 files, including C# constants in `src/M365Gateway.Server/Endpoints/AdminEndpoints.cs`,
   `Mcp/McpGatewayEndpoint.cs` and `Program.cs`, the admin console and stdio bridge `package.json`
   files, `apps/mcp-stdio-bridge/bridge.mjs`, `deploy/docker-compose.yml`, and the verifier literals in
   `scripts/verify-deploy.mjs`.
4. Merge the change. Run the workflow manually from `main` with `dry_run` left `true`, and check the job
   summary and the `sbom` artifact.
5. Create an annotated tag on the merged commit and push it. The tag push starts the release:

   ```sh
   git tag -a vX.Y.Z -m "vX.Y.Z" <merged-commit-sha>
   git push origin vX.Y.Z
   ```

6. Approve the `release` environment for the `publish-image` and `release` jobs.

## Verify a published image

Replace `OWNER` and `DIGEST`. The digest is in the GitHub Release notes. These commands have not been run
against a real release.

```sh
cosign verify ghcr.io/OWNER/m365-agent-gateway@sha256:DIGEST \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity-regexp '^https://github.com/OWNER/m365-agent-gateway/\.github/workflows/release\.yml@refs/tags/v'

gh attestation verify oci://ghcr.io/OWNER/m365-agent-gateway@sha256:DIGEST --repo OWNER/m365-agent-gateway

# The SBOM attestation's predicate type is https://cyclonedx.org/bom, as set by actions/attest (src/sbom.ts).
gh attestation verify oci://ghcr.io/OWNER/m365-agent-gateway@sha256:DIGEST --repo OWNER/m365-agent-gateway --predicate-type https://cyclonedx.org/bom
```

## Maintainer configuration (not in the repository)

- `release` environment (Settings > Environments): add required reviewers. Restrict deployment to tags
  matching `v*`.
- Tag ruleset for `v*`: restrict creation, update and deletion to maintainers. A published tag should not
  move.
- GHCR: the first push creates the package. Afterwards, set its visibility and connect it to this
  repository. An organization policy can cap `GITHUB_TOKEN` permissions. The release jobs request
  `packages: write`, `id-token: write` and `attestations: write` explicitly, so a stricter policy can
  block them.
- Keep OIDC token issuance for Actions enabled (the default).

## Known issues

- `ci.yml` (2 uses) pins `pnpm/action-setup` to `f40ffcd9367d9f12939873eb1018b921a783ffaa`. `security.yml`
  (2 uses) pins `github/codeql-action/init` and `analyze` to `6c5e0c29fc5fd9142d11e4ec66d615dd8aeeb0fc`.
  The GitHub API returned HTTP 422 "No commit found" for both SHAs in their upstream repositories on
  2026-12-20, so those workflows cannot resolve these actions. Replace them
  with SHAs you have confirmed. The release workflow uses `pnpm/action-setup` `b906affcce14559ad1aafd4ab0e942779e9f58b1`
  (tag `v4.3.0`) instead.
- `scripts/verify-sbom.mjs` is not run by CI. Its output is not validated by a CycloneDX schema tool.
- The SBOM lists NuGet and npm packages from the repository lockfiles. It does not list operating system
  packages in the Docker base images.
- The Helm chart keeps `image.repository: m365-agent-gateway` with no registry. Deployments that pull
  from GHCR must set `image.repository` to the full GHCR path.
