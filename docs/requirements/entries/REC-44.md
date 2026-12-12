---
id: REC-44
title: "Install and upgrade self-check"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-44; grounding G3 (REC-44); Addendum PD17, PD18"
tag: PARTIAL
decisions: ["PD17", "PD18", "R6 of G3", "RC6 (pack content hash, not a stored signature)"]
owner-overlap: "REC-12 and REC-38 (signature integrity function), REC-45 (version bump fires the upgrade check), REC-31 (credential_policy), REC-28 (R2, permission table theory)"
screens: ["about/install-check"]
components: ["InstallCheckService.RunAsync (four new check codes)", "rule keys selfcheck.signature_rows_max and selfcheck.permission_sample_size", "SignatureIntegrity.CheckAsync (R1)", "AccessEvaluator (read only)", "install_check_result.checks (jsonb, no migration)"]
---

# REC-44 - Install and upgrade self-check

## Requirement

**Install and upgrade self-check.** After install or upgrade an administrator can run a self-check that verifies the audit chain and signatures (REC-12), runs permission smoke tests (REC-28 on a sample), checks the pack content signature (PLT-37) and stores the result as a retained record with version, time and who ran it. Acceptance (F3): a deliberately broken permission fails the check and the stored result shows it. Priority: Should (Pack-1). Source: 21 CFR 11.10(a); PLT-03; PLT-37.

## Grounding

Tag: PARTIAL. Source: G3 REC-44, re-verified on main 6bc2978c, with one correction.

- `InstallCheckService.RunAsync` runs `audit_chain`, `migrations_applied`, `rls_forced`, `key_ring_protected`, `clock_health` and `pack_content_signature` (hard-coded `not_available`), rolls up fail, warn or pass, undoes the chain verification's own writes with a savepoint and stores `app.install_check_result` with audit `platform.install_check.completed|failed`; a throwing check stores `error`; a manual run needs `configuration.administer`, once a minute (`Modules.Operations/ReleaseAndClockHealth.cs:165-250`).
- **Correction to G3:** `platform.pack_content_version` has no signature column (`M002_PlatformRegistry.generated.sql:263-277`); a signed import is verified at import (`Tools/Program.cs:14,53`) and nothing is stored to re-check. A stored-signature check cannot be built without new storage.
- Not found: a signature check, a permission smoke test.

## Design

Four checks are appended (jsonb, no migration; still read-only inside the savepoint):
- `signature_integrity`: R1's function over at most `selfcheck.signature_rows_max` rows; a mismatch FAILS; rows beyond the cap give `warn` "sampled".
- `permission_smoke`: compares up to `selfcheck.permission_sample_size` baseline-role grants with the seeded defaults and asks the evaluator for a synthetic no-grant context, which must deny every sampled permission; a missing, extra or allowing grant FAILS and names the permission.
- `pack_content_integrity`: SHA-256 of the stored content of each shipped pack version against the embedded file; signed-import versions are `not_checked_imported`; mismatch FAILS. `pack_content_signature` stays `not_available` with text saying signatures are verified at import.
- `credential_policy`: `warn` when `security.credential_review_periodic` is true and `security.access_review_interval_days` is 0.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): an upgrade that stops halfway must show its state, not hide it, so a failing check is stored and shown [SME]. Records lens (Walter Fontaine persona): a signature mismatch is the one finding that must fail loudly [SME].

## Acceptance

### REC-44-AC1: a deliberately broken permission fails the check and the stored result shows it
- **Given** Alpha (synthetic) with the seeded baseline roles and the pack on
- **When** one baseline grant is removed (a Technician loses a seeded permission) and Priya Raman runs the manual check, and separately Technician is given `users.administer`
- **Then** both runs store a result `fail` whose `permission_smoke` check names the permission, the outcome rolls up to fail, and restoring the grant gives a passing run

### REC-44-AC2: an altered signature fails the check and the check changes nothing
- **Given** one `signed_content` altered through owner SQL in a scratch copy
- **When** the self-check runs
- **Then** `signature_integrity` fails naming the first mismatch, the audit chain's own tables are unchanged by the run (savepoint undone), and an unaltered copy passes

### REC-44-AC3: isolation and one result per version and trigger
- **Given** an altered signature in organization Bravo only, and two Workers running the upgrade check for Alpha at the same time
- **When** Alpha's check runs
- **Then** Alpha's `signature_integrity` passes (it reads only Alpha's rows), exactly one stored result exists per release and trigger, and a manual run within a minute of the previous is refused 429

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC44_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
