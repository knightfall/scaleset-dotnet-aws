# Publish a controller release

The release process distributes the controller as two Linux OCI archives through
[GitHub Releases](https://github.com/knightfall/scaleset-dotnet-aws/releases).
Each architecture has an SPDX image SBOM and a Grype advisory report. The
release also includes the license, a source-bound manifest, and SHA-256
checksums. Use the
[deployment runbook](../operator-runbook.md) to import the selected image into
the operator's ECR repository and qualify it for deployment.

GitHub Actions uses OIDC to sign the build provenance for `release.json`.
Only the final step of the protected publish job receives the owner's temporary
fine-grained personal access token (PAT). The ordinary `GITHUB_TOKEN` has read
access. Operators authenticate separately to their ECR registry when importing
an archive. [GitHub artifact attestations](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations) · [GitHub Actions job token](https://docs.github.com/en/actions/concepts/security/github_token)

## Configure protections once

**One-time approval for `v0.1.0-rc.1`.** In `knightfall/scaleset-dotnet-aws`
(repository ID `1468705707`), the owner `knightfall` (user ID `1456008`) must
be the sole writer, dispatcher and sole named production reviewer. For this
tag only, the main rule may require zero PR approvals with last-push approval
off. Strict Actions `check` and CodeQL checks, stale review dismissal,
resolved threads and squash merges still apply. Allow the owner to approve
production and keep administrator bypass disabled. Manually approve both
the settings check and the verified publication run. This is a single-person
decision. All other versions require the independent reviews below.

- In active repository rulesets, protect `main` from deletion and non-fast-forward
  updates. Require squash-merged pull requests, resolved threads, and the strict
  `check` status from GitHub Actions. Require at least one approving review,
  dismiss stale approvals on new commits and require approval of the latest
  push by someone other than the pusher. Apply these
  [review rules](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets#require-a-pull-request-before-merging)
  to workflow changes too. Keep the bypass list empty.
- Protect all `refs/tags/v*` against updates and deletion with an empty bypass
  list. Require a separate creation restriction with only the repository
  administrator role (`RepositoryRole` ID `5`, always). Keep the owner as the
  sole administrator. The rule applies to the owner's other credentials too.
  Never create the tag manually or use another workflow to publish.
  Enable immutable releases in the repository settings.
- Create a `production` environment. Select the deployment branch policy
  **Selected branches and tags**, with a single branch rule for `main`.
  Configure required reviewers, prevent self-review and disable administrator
  bypass. The dispatcher needs a different person to approve production.
- Add the `production` environment secret `RELEASE_SETTINGS_READ_TOKEN`.
  Use a fine-grained token from an administrator, scoped to this repository
  with **Administration** read access, the required **Metadata** read access,
  and an expiration. The workflow uses it for the immutable-release setting,
  default branch and active repository rulesets. Candidate retrieval,
  environment and approval history checks, and attestation verification use
  the job's read-only `GITHUB_TOKEN`.

## Prepare a temporary publisher PAT

For each promotion, the owner creates a [fine-grained PAT](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens)
with a one-day expiration. Select **Only select repositories** and choose
only `knightfall/scaleset-dotnet-aws`. Grant **Contents** read and write and
the required **Metadata** read. Leave all other permissions disabled.
Record the selection, permissions and expiry without copying the value.
Store it only as the `production` environment secret `RELEASE_PUBLISHER_PAT`.
Keep it separate from the read-only settings credential. Never pass either
token as a workflow input or store it at repository or organization scope.

The publisher checks the [authenticated user](https://docs.github.com/en/rest/users/users#get-the-authenticated-user)
against the repository owner and dispatcher's numeric IDs before draft
creation and again before publication. It requires a fine-grained PAT and
a [GitHub expiration header](https://github.blog/changelog/2021-07-26-expiration-options-for-personal-access-tokens/)
with at most 72 hours remaining. An absent or unusable expiry stops publication.
The identity check cannot prove the full repository selection or permission
grant. Verify both at issuance. After the attempt, **revoke the PAT and
remove the environment secret**, including after failure or cancellation.
Deleting a secret alone leaves its token usable.

## Qualify publisher authority

A [Contents writer can create releases and upload assets](https://docs.github.com/en/rest/releases/releases#create-a-release).
A protected tag alone cannot protect a mutable draft. The owner must dispatch.
Outside the one-time RC approval, use a different, individually named
production reviewer. Only the owner and the **actual approver** may hold
human write access, including inherited grants. Keep other contributors at
Read or Triage, using forks. Where those roles are unavailable, remove
collaborator write access before proceeding. For the owner-reviewed RC,
any other writer blocks publication.

Before each dispatch, obtain a signed-off effective permissions inventory.
Check the [collaborator list](https://docs.github.com/en/rest/collaborators/collaborators#list-repository-collaborators),
inherited rules, owner and enterprise powers, enabled Apps, deploy keys,
tokens, other environments, workflows at every runnable ref and the identities
that can change them. Require the publisher to be the sole automation with
release write access. Account for every other way to obtain Contents write.
Review all existing tags, releases and drafts for provenance and ownership.
Freeze permission and key changes during promotion. If an exception is
necessary or any authority is unknown, hold publication.

In an authorized isolated qualification repository with equivalent rules,
confirm a separate contributor cannot create a release on a protected test tag
or upload an asset to a test draft. Confirm a separate test PAT can complete
the approved flow with a new test version, the correct target commit, all asset digests
and enforced immutability. Check the published bundle independently. Never
use production for negative tests. Retain the sanitized principal and grant
inventory, test outcomes, run IDs and reviewer sign-off. The workflow checks
visible collaborators and the [actual approval](https://docs.github.com/en/rest/actions/workflow-runs#get-the-review-history-for-a-workflow-run)
twice. It cannot enumerate every installation or prove external controls.

Before dispatch, qualify the **exact settings token** intended for production.
To check the stored token, dispatch **Check production release settings** on the
selected `main` commit. A production reviewer approves the read-only job. It
uses the existing environment secret and reports only a sanitized result. It
requires the same ruleset predicate as publication for `main`, tag immutability
and tag creation. The workflow rejects a repository or organization secret
with either release secret name before requesting approval. This check does
not receive the publisher PAT. [GitHub Actions secrets](https://docs.github.com/en/actions/reference/security/secrets)

```sh
repo=knightfall/scaleset-dotnet-aws
tag=v0.1.0-rc.1  # Select the intended release tag.
gh secret list --repo "$repo" --env production
gh workflow run release-settings.yml --repo "$repo" --ref main -f "tag=$tag"
```

Record the run and attempt for the selected commit after **Check the stored
production credential before tagging** succeeds. Immediately before dispatch,
check that `RELEASE_SETTINGS_READ_TOKEN` is still present as a `production`
environment secret and its update time predates that job's start. Repeat the
check if the tag, secret or selected commit changes. The protected publish job
independently checks the current rulesets again after its own approval.

When provisioning a token, you can also run the same check in Bash from the
reviewed checkout before storing that exact token as the environment secret.
Save only the pass or fail result.

```bash
read -r -s -p 'Release settings token: ' release_settings_token
printf '\n'
GITHUB_REPOSITORY=knightfall/scaleset-dotnet-aws \
  RELEASE_TAG="$tag" \
  RELEASE_SETTINGS_READ_TOKEN="$release_settings_token" \
  bash .github/release/production.sh --settings-only
unset release_settings_token
```

GitHub can omit `bypass_actors` based on a caller's ruleset access. Another
credential with the same issuer and scopes cannot establish visibility for
the intended token. Hold the tag and publication if the token has expired,
visibility cannot be established, or the ruleset evidence is incomplete.
Bring the failure to the maintainer with the sanitized check result.

[GitHub deployment environments](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments) · [GitHub immutable releases](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes) · [Immutable releases API permissions](https://docs.github.com/en/rest/repos/repos#check-if-immutable-releases-are-enabled-for-a-repository) · [Ruleset detail and bypass visibility](https://docs.github.com/en/rest/repos/rules#get-a-repository-ruleset)

## Select a verified candidate

Record the source, hosted controls, native evidence and outstanding holds in the [qualification record](../qualification-record.md). Keep publication on hold while a required check is pending or failed.

Every push to `main` builds both native architectures. A manual dispatch on `main` can refresh candidate evidence. Pull requests into `main` trigger the two native jobs for controller source, dependency and build configuration, embedded schemas, configuration and Core test fixtures, and the image/release helpers. A documentation-only PR does not request these builds. The PR jobs select and verify the event's exact head repository and commit with read-only checkout. A fork may need maintainer approval to run. PR artifacts are review evidence. The sealing job runs only for the canonical repository on `refs/heads/main` outside pull requests. Local fork fixtures verify source selection and refusal of a different head. Qualifying GitHub's hosted fork token, approval, and both runner pools remains a separate check. [GitHub pull request events and fork restrictions](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#pull_request)

1. Select a commit on `main` whose [CI push run](https://github.com/knightfall/scaleset-dotnet-aws/actions/workflows/ci.yml) passed. Review the changes and qualification notes. Choose a `vMAJOR.MINOR.PATCH` tag, with an optional prerelease suffix such as `-alpha.1`.
2. Select the successful [Controller release candidate](https://github.com/knightfall/scaleset-dotnet-aws/actions/workflows/release-candidate.yml) run at that same commit. Native GitHub-hosted amd64 and arm64 jobs hash and upload each original OCI archive immediately after smoke testing. Separate read-only jobs run Grype and Syft on copies. A fresh job checks both reports against each original archive, platform and native SHA-256. Suppressed matches, a High, Critical or unknown severity, scanner failure, or missing or stale database evidence block sealing. The main signing job rechecks the original hashes, commit, run ID, attempt and verified manifest SHA-256 before attesting `release.json` and uploading the combined artifact for 30 days. Rebuild candidates predating schema 4. Review the [image advisory record](IMAGE-SECURITY.md) when the base or scan results change.
   When updating the [scanner pins](../../.github/release/scanner.py), review both Linux release checksums from [Grype](https://github.com/anchore/grype/releases/tag/v0.122.1) and [Syft](https://github.com/anchore/syft/releases/tag/v1.57.2). Independently hash the extracted regular executables for both architectures. Commit both sets of hashes with the versions and review report format changes before running a candidate.
   Both native jobs verify the Docker client and daemon versions against the Engine version pinned in the workflow before building.
3. [Download and verify the candidate](VERIFYING.md#inspect-an-actions-candidate). Record its run ID, attempt and verified manifest SHA-256 for dispatch. At inspection and again after approval, the sealed artifact and both Grype database builds must be at most 72 hours old. The 30-day artifact retention is for inspection and evidence. If the build needs a retry or evidence ages out, rerun all candidate jobs or dispatch a new candidate from the same main head and review the new attempt.
4. Confirm that the exact production settings token passed the read-only check and remains valid. Choose an unused version with no tag, draft or release. Leave tag creation to the approved publisher. Check the CI run and candidate run before dispatch. Dispatch from `main` while it points to that commit.

```sh
repo=knightfall/scaleset-dotnet-aws
tag=v0.1.0-rc.1  # Use the same tag as the successful settings check.
candidate_run_id=123456789  # Replace with the selected main candidate run ID.
candidate_attempt=1        # Replace with the inspected run attempt.
candidate_manifest_sha256="<sha256-from-the-inspected-manifest>"

gh workflow run release.yml --repo "$repo" --ref main \
  -f "tag=$tag" -f "candidate_run_id=$candidate_run_id" \
  -f "candidate_attempt=$candidate_attempt" -f "candidate_manifest_sha256=$candidate_manifest_sha256"
```

## Approve publication

The verification job checks that the tag is unused and main still matches. It checks the exact main CI and candidate attempt,
build provenance, payload digests and freshness before `production` approval. Compare
its run summary with the recorded commit, tag, candidate run, attempt, artifact
ID and manifest digest. The protected job rechecks the exact attempt and
artifact ID, downloads that artifact, rechecks the approved manifest SHA-256
and every payload, and verifies the current branch, tag and production protections
before using the temporary PAT. Start a fresh dispatch for every attempt to
publish. The approval history is run-scoped, so publication rejects reruns.
The publisher creates a new draft at the exact commit, uploads only the nine
verified files, and checks the draft ID, author, target, asset IDs, names,
sizes, states and SHA-256 digests before publishing that ID. Publication
creates the tag. The job checks the immutable release and final tag commit.
A prerelease suffix produces a GitHub prerelease.

If a request times out or any check fails, stop. Inspect the draft, tag,
release and audit events before any separate recovery decision. Preserve
evidence. Never adopt a partial draft, retarget a tag or overwrite a release.
Use a new version to supersede an immutable release. Keep an independent
approval record with the tag, commit, candidate run ID, attempt, artifact ID,
manifest digest, production approval and publication run so a consumer can
reject another attested bundle for the same commit.
[GitHub release API](https://docs.github.com/en/rest/releases/releases) ·
[Release asset digests](https://docs.github.com/en/rest/releases/assets)

After publication, verify the public release and its assets from a fresh
directory. Qualify live AWS, GitHub and OTLP targets through the
[deployment checks](../emulator-boundaries.md#pending-target-checks).
