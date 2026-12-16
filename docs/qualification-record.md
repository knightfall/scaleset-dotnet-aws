# Qualification record for one candidate and target

**Decision pending.** Copy this template to a private evidence store. Start a
new record for each AWS account and Region, GitHub host, scope and credential
type. Repeat profile checks for each enabled binding. A passing offline test,
a pull request build or an earlier repository canary cannot qualify another
target. Keep unverified controls pending.

Obtain explicit approval for the named test resources, identities, cost and
traffic ceilings, window and rollback owner before any live work. Use an
isolated canary scope with synthetic jobs and test data. Use a separate
repository with equivalent protections for publication rehearsals. Production
publication requires its own approval. Never change production to obtain a
negative test result.

## Freeze the inputs

Fill every row before running its checks. Keep resource IDs in restricted
evidence. In shared reports use references and hashes. Exclude credential
values, raw metadata responses, headers, private keys, JIT or OFFER contents,
HELLO payloads and signed requests. Record permission decisions and sanitized
outcomes even when access is denied.

| Record | Values to capture |
| --- | --- |
| Authorization | Approval reference, window in UTC, operator, independent reviewer, isolated resources, maximum jobs, request rate, spend limit, stop conditions and rollback generation |
| Source | Repository, full main commit, passing push CI run, resolved .NET SDK, Node, npm, CDK CLI and library versions, NuGet and npm lock digests, [released Client and Listener identities](dependency-baseline.md#release-identity) |
| Candidate | Workflow and run ID, attempt, immutable artifact ID, creation time and digest, verified schema 4 `release.json` SHA-256, signer identity, attestation reference and proposed unused tag |
| Per architecture | Linux amd64 or arm64, base index and child digests, Docker version, archive SHA-256 before upload and at sealing, OCI manifest, config and registry manifest digests, SPDX and Grype report hashes, executable pins, database schema and build time |
| GitHub | Tenant host and canonical scope, repository, credential type, installation or enterprise grant identifier, authorized repositories, runner group, scale set name and ID, managed labels and workflow revision |
| AWS | Account, Region, deployment identity, stack ARN and generation, cluster and task ARNs, task revision, controller image digest, role ARNs and stable IDs, runtime S3 bucket owner, key, object version and emitted SHA-256 |
| Data and network | Lifecycle table ARN, physical ID and owner, due index, backup reference, queue and DLQ ARNs, event rules, key ARNs and policy digests, VPC, subnets, AZs, routes, security groups, telemetry receiver and secret version IDs |
| Per profile | ID and state, backend, maximum runners, warm reserve, startup budget, bootstrap role ARN and ID, HELLO route and reservation, plus the backend details in the checks below |

For each step retain a row in this log. A failure or unknown leaves the
affected scope on hold. Mark a step inapplicable only for an excluded backend
or feature, with its disabled configuration and independent review recorded.

| Step and binding | Expected and observed result | UTC and operator | Sanitized evidence URI and SHA-256 | Status and reviewer |
| --- | --- | --- | --- | --- |
| All required steps | Awaiting approved target and candidate | Pending | Pending | Pending |

## Candidate and hosted controls

### Build and SDK

- [ ] On the frozen commit verify locked restores, `make check`, the release helper tests, documentation links and the [released SDK contract](dependency-baseline.md).
- [ ] Record the default parallel lifecycle results and host resources. Keep diagnostic serial results separate.

### Native archives

- [ ] In the authorized qualification repository, check fork approval and both native pools. Match the read-only checkout to the exact fork head and confirm pull requests have no publishing privileges, environment secrets or main sealing step.
- [ ] Follow [candidate selection](releases/PUBLISHING.md#select-a-verified-candidate) and [independent inspection](releases/VERIFYING.md#inspect-an-actions-candidate).
- [ ] Require both native smoke and health runs. Match the tested bytes to each scanner input and sealed archive. Verify the two scanner binaries against separately reviewed pins.
- [ ] Match the inventories and reports to their platform, manifest and config. Confirm all checksums, source, run, attempt, provenance and the independently computed manifest digest.
- [ ] Reject changed bytes, mismatched or missing reports and stale evidence. At inspection and after approval require artifact and both database ages in the range 0–72 hours.
- [ ] Rebuild the whole attempt if stale.

### Vulnerability disposition

- [ ] Review [vendor applicability](releases/IMAGE-SECURITY.md) on both installed inventories. Require zero Critical, High or unclassified matches.
- [ ] Record package, version, vendor fix status, exposure rationale, owner and review date for each residual finding. A failed scan cannot be promoted.

### Approval settings

- [ ] With authorized settings access review effective repository and inherited rules, workflow editing powers and exceptions. Follow [production protections](releases/PUBLISHING.md#configure-protections-once).
- [ ] Confirm strict Actions `check`, squash, resolved discussions, stale dismissal and no main bypass. Verify main-only production deployment and no administrator bypass.
- [ ] For `v0.1.0-rc.1` only, record the [owner approval exception](releases/PUBLISHING.md#configure-protections-once), required CodeQL result, sole writer and actual manual production decisions.
- [ ] For other tags, require independent latest-push and production approval with self-review prevented. In the qualification repository verify that a writer alone cannot land a workflow edit and that a new push invalidates approval.
- [ ] Record the tag, main commit and read-only settings check run.

### Publication rehearsal

- [ ] Follow [publisher qualification](releases/PUBLISHING.md#qualify-publisher-authority). Inventory humans, inherited powers, Apps, keys, token scopes, runnable workflows and existing drafts and tags.
- [ ] Freeze grants. Verify the dispatcher and approver against the effective writer inventory before and after approval. Confirm the sole administrator is the owner and only that role may create protected tags. Keep update and deletion bypass lists empty.
- [ ] Record the [temporary publisher PAT](releases/PUBLISHING.md#prepare-a-temporary-publisher-pat) owner, selected repository, permissions and expiry. Confirm revocation and secret removal after the attempt. Keep token values out of evidence.
- [ ] In the isolated repository verify a separate intended contributor cannot publish on a protected test tag or upload to a draft.
- [ ] With explicit rehearsal approval, confirm the approved path alone checks all nine draft assets, then creates the tag at the verified commit on immutable publication.
- [ ] Independently [verify the bundle](releases/VERIFYING.md) and confirm a substituted test copy fails. Keep IDs and outcomes. Leave production untouched.

## AWS preflight and isolated canary

### Dry-run

- [ ] Keep the [supported target and TLS options](dependency-baseline.md#session-recovery-and-qualification-boundary). Verify the configured GitHub.com or hosted GHE.com tenant, exact App installation and repository or organization access, or the enterprise PAT grant. Qualify each separately.
- [ ] Start with the [protected dry-run path](operator-runbook.md#preflight-and-apply) and [profile checks](profile-bindings.md#choose-and-record-the-bindings).
- [ ] Compare the diff and signed-off runtime bytes to the exact version, owner, digest and generation read by the controller. Keep the task and execution roles separate. Check permitted S3 and KMS access and reject a wrong version, bucket owner or key.
- [ ] Confirm the default dry-run controller cannot write lifecycle state, launch, invoke bootstrap or retrieve GitHub secrets. Account separately for the deployer's initial table reservation. Qualify optional inspection separately.
- [ ] Keep real repository demand closed.

### Table ownership

- [ ] For imports, apply the [ownership procedure](operator-runbook.md#reserve-an-imported-lifecycle-table) under a writer freeze.
- [ ] Record single-Region ACTIVE status, reservation and ABAC propagation, key schema, index and table UUID. For a new reservation retain the complete zero-row scan before the claim. Verify the permanent marker matches the deployment, stack and table.
- [ ] On isolated equivalents, verify a competing deployment, an unmarked nonempty table, missing authorization and a replacement UUID all fail before active grants.
- [ ] Reconcile an uncertain first claim with identical inputs. Verify no overwrite, unchanged marker, fenced owner transactions, intended index reads and denied foreign partitions and marker changes.
- [ ] Confirm the plan rejects import of a managed table and preserves existing physical resources.

### Effective access

- [ ] Match actual controller cluster and task, CloudFormation role ID, STS principal, IAM IDs and metadata. Prove the configured trust paths and both approved and denied grants per [role separation](profile-bindings.md#secrets-and-role-separation).
- [ ] Verify denial for an older secret version, a different key, an unintended service and a wrong encryption context. Only the active application role reads selected GitHub `AWSCURRENT` secrets.
- [ ] Only the controller execution role injects the selected telemetry secrets. Exercise rotation and sanitized denial reporting. Verify bootstrap, execution and controller identities stay distinct as required.

### Placement and routing

- [ ] Verify the private ENIs, subnet and AZ, account, routes, security groups, no public IP, DNS and TLS connectivity for each role. Exercise the intended regional pass-role permissions and denied alternatives. Record a non-`us-east-1` Region for the Fargate condition check.
- [ ] Check exact launch resources and ownership tags. Require a restricted active canary with the pinned generation and one synthetic job per target.
- [ ] Confirm the runner group admits only intended repositories, the managed label routes to its own set, JIT registration matches the allocation, and completion causes a single retirement.

### EC2

- [ ] Record template ID and version, AMI, architecture, reviewed UserData digest, network, instance profile, actual role ID, metadata options and all inherited and explicit [EBS mappings and keys](profile-bindings.md#ec2-volume-keys).
- [ ] Confirm changing a diagnostic alias cannot change a pinned launch. Exercise the [isolation checklist](ec2-runner-bootstrap.md#qualify-the-isolation-boundary-before-enabling-status) including supervisor-only IMDSv2, denied IPv4 and IPv6 metadata for job and nested rootless processes, no privilege escalation path, private RAM, no swap and cleanup.
- [ ] Leave STATUS disabled until the exact qualified proof and grant agree. Record a real placement result. Keep alternate-AZ retry pending without the required conclusive capacity evidence.

### Fargate

- [ ] Match the exact cluster and long task ARN, task family and revision, platform, Linux architecture, image digest, command, role ARNs and IDs.
- [ ] Verify [task and quota evidence](profile-bindings.md#fargate-task-network-and-quota), fresh regional vCPU use and margin, available addresses, metadata and ENI.
- [ ] Check that a changed identity, unavailable role lookup, stale quota or mismatched revision each prevents a new launch.
- [ ] Run the [bootstrap checks](fargate-runner-bootstrap.md#qualification) including non-root PID 1, read-only mounts, no capabilities, private scratch and RAM, cgroup v2 with swap disabled, normal exit, SIGTERM and cleanup.
- [ ] For a full warm pool verify online, idle status and exact scale set membership with the intended GitHub grant. An inconclusive result must hold admission.
- [ ] Treat the task identity as available to job code. Require denied controller, peer, GitHub secret, inbox and STATUS access.

### HELLO and OFFER

- [ ] For each backend compare two sessions in one profile and a third under a different profile role. Match STS `RoleId:ShortTaskId` or `RoleId:InstanceId` to the signed ingress identity.
- [ ] Verify one immutable HELLO per session, unchanged expiry on exact retries, changed-key rejection, issuer and expiry checks, and exactly one conditional consumption of that principal's OFFER.
- [ ] Test denial for peer keys, another table, direct HELLO writes, direct Lambda and other roles' endpoints. Verify neither loss of a reply nor an expired receipt starts an unconfirmed task.

### Fargate concurrency

- [ ] Follow the [registration cutover](operator-runbook.md#cut-over-runner-hello-registration). Record the API ID, gateway writer grant, inbox policy, stream ARN, enabled mapping and broker capacity.
- [ ] Verify the 202 pending, 204 accepted, 409 conflict and unconfirmed paths. Confirm 48-hour inbox retention by inspecting the initial TTL and check the one-hour HELLO expiry independently. In an approved ten-slot canary use ten simultaneous task sessions on one role. Verify `no-docker` is a managed label if selecting it in `runs-on`. A runner group alone does not provide that label.
- [ ] In the first task, use an approved test client to delay receipt handling locally. With explicit capacity approval submit 40 identical retries from that same session at 20 per second for two seconds. If the rate is outside the approved ceiling, keep this step pending.
- [ ] Keep the production bootstrap limits intact. Require the other nine sessions to confirm independently within 25 seconds of each start. Release the hold within the first task's budget.
- [ ] Compare all ten records and verify one unchanged expiry per principal. Repeat at the approved peak concurrency for one 25-second window with a separate profile as a control. Cap the repeat at the lower of 20 retries per second or the approved rate and record the actual ceiling.
- [ ] For smaller authorized targets test their approved maximum and limit the claim accordingly. Record per-task results, throttles, HTTP counts, inbox writes, iterator age, cold starts, errors and latency.
- [ ] Distinguish service redelivery from a new submission. Abort at the authorized request or spend ceiling, peer timeout, cross-role success or production impact.

## Failure handling, rollback and sign-off

### Fencing

- [ ] Run `preflight clock` with the exact platform and verify task metadata, clock status and bound. Replace a canary controller under demand. Capture lease epoch, owner, exact predecessor task, authoritative terminal observation and time margin.
- [ ] Confirm the successor remains read-only until exact predecessor termination and the clock margin are established. Reject operations under the old fence and reconcile the original journal before resuming admission.
- [ ] If [predecessor capture](controller-predecessor-capture.md) is enabled, qualify the dedicated event delivery, read permissions and observation window.
- [ ] Verify that an unknown predecessor blocks takeover.

### Listener and provider recovery

- [ ] Exercise natural session token expiry, credential renewal during a synthetic job and an independent process restart. Check that uncertain delivery, expired authority and an unavailable former session keep only the affected work held. Record recovery time and the exact evidence that permits progress.
- [ ] Exercise the actual [target and credential combination](emulator-boundaries.md#github-scope-and-recovery-evidence). Verify exact attribution and durable application checkpoints on delivery, ACK loss and owner change.
- [ ] Record scope, set, session, confirmed cursor, pending ID, journal revision and resolution. Retire only the old session under current authority.
- [ ] A replayed ACK 204, missing response, 400, 404 or elapsed time alone cannot prove history. Require authoritative retirement and a new session with a fresh checkpoint before admitting replacements.
- [ ] Verify an ambiguous launch or JIT handoff preserves its identity and token, holds work across restart and causes zero duplicate launches or JIT issuance.
- [ ] After a lost Fargate launch reply exercise restart, delayed visibility and a short-lived task. Compare the request digest, original cluster and token identity on any guarded replay. Require valid ownership and clock evidence, the 50-minute cutoff from earliest possible send and the request margin. Beyond the cutoff require observation only.
- [ ] Preserve occupied and unknown runners. Keep [conservative defaults](emulator-boundaries.md#conservative-defaults) in place.

### Events and observability

- [ ] Qualify [encrypted delivery](operator-runbook.md#qualify-encrypted-observation-delivery) with real canary EC2 and ECS events for enabled providers.
- [ ] Verify EventBridge source restrictions, queue, DLQ and KMS grants. Check duplicates and stale or reordered observations wake authoritative readback without premature cleanup.
- [ ] Record delivery, redrive and recovery times. Verify OTLP DNS, TLS, authentication, rotation, bounded series, receiver failure and redaction. Exercise CloudWatch alarms, record the on-call response and verify health, readiness and drain under lost authority.

### Rollback and isolated restore

- [ ] Exercise [retirement](operator-runbook.md#add-drain-and-retire-a-profile) and a compatible higher generation with the same ownership, immutable bindings and grants.
- [ ] Verify exact tombstones before grant removal. For [isolated restore](operator-runbook.md#recover-from-a-dynamodb-backup), freeze old writers, preserve source evidence, verify backup contents and encryption, restore separately, and deny old runner access.
- [ ] Verify the new physical table ID, TTL, PITR, indexes and independently approved ownership binding. Use consistent, paginated reads to purge only restored `HELLO#`, `OFFER#` and untrusted `STATUS#` rows. Re-scan to confirm their absence.
- [ ] Never replay an old inbox. Reconcile every lease, catalog, checkpoint, journal and provider observation, including post-backup effects. A rejected restore binding or ambiguous operation stays on hold.
- [ ] Record recovery time, data loss window and zero duplicates before any separately approved reopening.

### Decision

- [ ] The operator and independent reviewer record the exact supported scope, evidence references, residual risks, unresolved holds, approval time and expiry.
- [ ] Confirm no failed or pending required step remains. Repeat affected checks after identity, grant, scope, platform, route, policy or image changes.
- [ ] Recheck candidate freshness and branch head immediately before any separate release decision.
