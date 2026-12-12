---
id: REC-38
title: "Retrieval throughout retention and restore verification"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-38; grounding G3 (REC-38); Addendum PD17"
tag: PARTIAL
decisions: ["PD17", "R2 of G3 (hash_alg not widened)"]
owner-overlap: "REC-12 (R1, bulk verify function and signature_verification_run), REC-10 (R1, hash_alg identifier), REC-44 (self-check caller), REC-57 (R4, verification runs report)"
screens: ["ops/restore (runbook)", "about/install-check"]
components: ["Wrenchwell.Tools audit-verify --signatures", "scripts/ops/restore.sh and restore.ps1 step 8b", "docs/runbooks/restore.md", "HashAlgorithms.Verify (dispatch by stored identifier)", "structural scan for hash_alg writers"]
---

# REC-38 - Retrieval throughout retention and restore verification

## Requirement

**Retrieval throughout retention.** Signed records and their signatures stay retrievable and readable for the whole retention period set under WOM-49. Upgrades keep old records readable; the hash algorithm identifier (REC-10) lets old signatures be verified after an algorithm change. The restore acceptance in PLT-03 adds: after a restore into a clean environment, every signed record passes REC-12. Acceptance (F3): after the test restore the verify action reports zero mismatches over the sample; a record signed under an earlier algorithm still verifies after an upgrade. Priority: Must (Pack-1). Source: 21 CFR 11.10(c); WOM-49; PLT-03. Open question: Q13.

## Grounding

Tag: PARTIAL. Source: G3 REC-38, re-verified on main 6bc2978c.

- Nothing signed is purgeable (`pack_record`, `record_signature` and followers are `purge: false`, `Data/Seed/system-seed.json:327-329`, per grounding); retention floor and anchors are built (Run 9 PEN-15, PEN-16).
- `hash_alg` is stored on the signature tables and its CHECK allows only `sha256-jcs`; `SignaturePolicy.RecordHash` has no algorithm switch (`Work.Contracts/SignatureContracts.cs:105`).
- Restore runs `Wrenchwell.Tools audit-verify` at step 8 only (`scripts/ops/restore.sh:29,213-222`; `Tools/Program.cs:22,120,132`); the runbook lists no signature check; the nightly job seals and verifies the chain only (`Hosting/OrganizationJobs.cs:254-272`). The bulk signature check and its run table belong to REC-12 (R1).

## Design

- Callers of R1's `SignatureIntegrity.CheckAsync`: `audit-verify --signatures` (exit 1 on a mismatch, naming the first record, signer and time), `restore.sh` and `restore.ps1` step 8b, and the self-check (REC-44). The runbook verify steps gain the signature step.
- `HashAlgorithms.Verify(hashAlg, content, storedHash)` dispatches on the stored identifier; one entry (`sha256-jcs`); an unknown identifier is `algorithm_unsupported`, never a mismatch and never a re-hash. A structural scan fails if `hash_alg` is written outside the signing services. The CHECK is not widened (PD17); a future algorithm verifies old rows by their stored identifier forever.
- No retention code is added; the existing scans stay the guard.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): show me the restore; an algorithm change must not strand old signatures, so verify by the stored identifier [SME]. Records lens (Walter Fontaine persona): a backup restored after a failure still has to verify every signature [SME]. The retention period is the customer's (Q13).

## Acceptance

### REC-38-AC1: after a clean restore every sampled signature verifies
- **Given** a backup of Alpha (synthetic) holding 200 signed pack records and work-order signatures, restored into a clean database by `restore.sh --test`
- **When** step 8b runs `audit-verify --signatures`
- **Then** zero mismatches are reported over the sample, the algorithm histogram shows `sha256-jcs` 200, the step passes, and the restore evidence records it

### REC-38-AC2: a planted alteration is named and fails the restore (negative control)
- **Given** the restored copy with one `signed_content` altered through owner SQL
- **When** the same step runs
- **Then** exit 1, the output names the record, signer and signing time, the restore test is not marked passed, and an unaltered restore of the same backup passes

### REC-38-AC3: an unknown algorithm is unsupported, not a mismatch
- **Given** a fixture row stored with `hash_alg` "future-alg" and an upgrade that keeps old records readable
- **When** the verify dispatch reads it and an old `sha256-jcs` record is verified after the upgrade
- **Then** the fixture is reported `algorithm_unsupported` (listed, not failed as altered), the old record still verifies, and the structural scan finds no writer of `hash_alg` outside the signing services (a planted writer is reported)

### REC-38-AC4: isolation and repeat runs
- **Given** Alpha with one altered row and organization Bravo with none
- **When** the check runs per organization, twice
- **Then** only Alpha reports the mismatch, both runs give the same counts and write one run row each (REC-12 table), and Bravo's result reads no Alpha row

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC38_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
