---
id: REC-12
title: "Verify action covers signatures (bulk run, nightly, restore)"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-12; grounding G1 (REC-12); Addendum PD17"
tag: PARTIAL
decisions: ["PD17 (RS: hash_alg not widened; bulk run in the nightly job, self-check and restore; mismatch fails)", "PD3", "PD10", "PLT-22", "RC10"]
owner-overlap: "REC-10 (one classifier), REC-13 (restore passes the run), REC-38 (retrieval after restore, R3), REC-44 (install self-check calls the service, R3), REC-57 (report of verification results, R4)"
screens: ["audit verify page (counts and first mismatch)"]
components: ["SignatureIntegrityService.VerifyAllAsync / ISignatureIntegrity", "app.signature_verification_run (M265)", "OrganizationJobs.RunNightlyOnRecordAsync", "POST /audit/verify-signatures", "Tools audit-verify", "records.signature.verifiedall"]
---

# REC-12 - Verify action covers signatures

## Requirement

**Verify action covers signatures.** The tamper-evidence verify action (PLT-22) and the nightly seal job also recompute every signature hash and report the first mismatch with record, signer and time. A report of "all signatures verified" shows the number checked and the time. Priority: Must (Pack-1). Source: S11 11.10(a) ("ability to discern invalid or altered records"), 11.70; PLT-22; SME:PN, WF. Acceptance (F3): after a test edit directly in the database, the verify action names the altered signed record; a clean run reports counts.

## Grounding

Tag: PARTIAL (the classifier and per-signature endpoints exist; the bulk run, report and nightly step are new). Re-verified on main 6bc2978c.

- Audit chain verify, the nightly model: seal, verify, eligibility; a break sets the job `failed` (`Hosting/OrganizationJobs.cs:272-299`); manual `POST /audit/verify` (`Api/Endpoints/RecordsEndpoints.cs:20-45` per grounding); `Tools audit-verify` exits 1 on a break and prints per organization (`Tools/OpsCommands.cs:156-190`); the restore runbook runs it (`docs/runbooks/restore.md:67,80`, per grounding).
- Per-signature verify and as-signed exist for both stores (`Api/Endpoints/SigningR3Endpoints.cs:28-35`; `Retention/RecordSigning.cs:800-831`). Nothing verifies all signatures: no `VerifySignatures` or `SignatureVerifier` in the repo (per grounding).

## Design

- `SignatureIntegrityService.VerifyAllAsync(trigger, ct)` (Retention; registered as `ISignatureIntegrity`): pages `app.signature` (with `app.signature_content`) and `app.record_signature` by keyset `(signed_at, id)`, 500 per page; per row the REC-10 classifier; the live rebuild only for a signature at the record's current version and not superseded; a pack signature below the current version whose result is `changed_after_signing` is counted `superseded_by_later_version`, NOT a mismatch (an ordinary edit or addendum is not tampering); a superseded work-order signature is checked stored-only.
- One append-only row per run in `app.signature_verification_run` (M265): counts by result and store, `hash_alg_counts`, mismatch count, first mismatch (store, signature, record, signer, time, result), up to 50 mismatches, trigger `job|manual|restore|self_check`; event `records.signature.verifiedall`.
- Entry points: the nightly job after the chain verify (a mismatch fails the job like a chain break); `POST /audit/verify-signatures` (`audit.view`, all sites; the first mismatch's ids only if the caller can see the record, else counts "at sites you cannot see"); `Tools audit-verify` second line and exit code (so `restore.sh` covers signatures unchanged); R3's self-check calls the service.
- Idempotent: a second run appends a second row; the run only reads signatures, never writes one.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Platform lens (Priya Nair persona): show me the restore; the same run must pass on a freshly restored database and say how many it checked [SME]. Records lens (Walter Fontaine persona): the report names the record, the signer and the time of the first mismatch so he knows where to look [SME]. The product reports; it never says the records are compliant.

## Acceptance

### REC-12-AC1: a clean run reports counts and the time (control that says yes)
- **Given** Alpha with 12 signatures (8 pack-record, 4 work-order), one record edited by an ordinary addendum, one record edited normally before the freeze existed, and Sam Reyes
- **When** Sam calls `POST /audit/verify-signatures`
- **Then** the answer reports `checked 12`, verified count, one `superseded_by_later_version` (not a mismatch), zero mismatches and the run time; one `signature_verification_run` row and one `records.signature.verifiedall` row exist

### REC-12-AC2: a direct database edit is named
- **Given** the clean state of AC1
- **When** the owner-context harness changes one field of one signed record at its signed version, then edits the `signed_content` text of another signature, then deletes the `signature_content` row of a work-order signature, then runs the verify
- **Then** the run reports three mismatches by kind (`changed_after_signing`, `stored_content_altered`, `content_not_stored`), the first mismatch names the record, signer and time, and `mismatches` lists all three; a locked, untouched record verifies clean in the same run

### REC-12-AC3: the nightly job and the restore check fail on a mismatch (negative control)
- **Given** the planted mismatch of AC2
- **When** the nightly job runs for Alpha and then `Tools audit-verify` runs against the same database
- **Then** the job is `failed` with a message of counts and no content, the Tools run prints the mismatch line and exits 1; after the harness restores the data both pass and the run rows from both are kept

### REC-12-AC4: isolation, visibility and concurrency
- **Given** Alpha's signatures, Bravo's administrator Nadia Cole with `audit.view`, Ravi Menon scoped to Plant 2, and a job and a manual run started at the same instant
- **When** Nadia and Ravi call the route, and both runs finish
- **Then** Nadia's run reads and reports Bravo's rows only; Ravi's answer gives counts and, for a mismatch at Plant 1, "at sites you cannot see" without ids; the two concurrent runs append two rows with no shared state; the table has an isolation class with `NC1_` and `NC2_`

### REC-12-AC5: a restore passes and the table is append-only
- **Given** a database restored into a clean environment
- **When** the run executes and the harness tries to UPDATE or DELETE a run row
- **Then** the run reports zero mismatches over the sample with a restore trigger row, the UPDATE is refused WW001, the DELETE 42501, and no audit or run row was purged

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC12_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
