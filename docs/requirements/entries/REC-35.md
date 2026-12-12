---
id: REC-35
title: "Access review"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-35; grounding G2 (REC-35); Addendum PD1, PD10, PD11, PD12, PD13, PD14"
tag: PARTIAL
decisions: ["PD1", "PD10", "PD11", "PD12", "PD13", "PD14", "RC2"]
owner-overlap: "REC-25 (R2, attestation), REC-47 (R4, training status), REC-31 (periodic review mode), REC-34 (lapsed checks), REC-32 (single-administrator flags), REC-52 (R4, external signers listed)"
screens: ["admin/access-review", "admin/access-review/:id"]
components: ["record type access_review (pack content, regulated)", "AccessReviewDueJobs (R3bJob, notice only)", "GET /access-reviews/due", "POST /access-reviews", "SigningHoldersQuery", "IKeyedPackRecords.GetOrCreateAsync with source_ref", "signature slot meaning review", "rule key security.access_review_interval_days"]
---

# REC-35 - Access review

## Requirement

**Access review.** On an administrator-set cycle the pack creates a review task for the administrator or security contact: who holds each signing permission, identity attestation date (REC-25), training status (REC-47), last sign-in, and deactivations since the last review. Completing the review is itself an audited record. Acceptance (F3): the task appears on the due date; completing it records who reviewed and what changed. Priority: Should (Pack-1). Source: 21 CFR 11.10(d); PMS-22.

## Grounding

Tag: PARTIAL. Source: G2 REC-35, re-verified on main 6bc2978c, with one correction.

- Review task machinery exists but is limited to subject kinds `work_order, calc_run, asset, location, pack_record` and needs a site (`Work/ReviewTaskService.cs`, `M086_ReviewTasks.sql:37-38`, per grounding). Inputs exist: last sign-in, `user_identity_attestation`, qualifications, role assignments, `user.deactivated` audit rows.
- **Correction to G2:** G2 proposed a Worker job that creates the regulated record. A Worker job acts as the system actor and `RegulatedActorGuard` refuses non-person actors on regulated records (`SharedKernel/RegulatedActorGuard.cs:10-23`), so the job cannot. The review record is started by a person; the job only sends the due notice.

## Design

- Pack record type `access_review` (regulated, one per cycle, addenda only after close), visible only to `Administrator` and `Read-only/Auditor`. `AccessReviewDueJobs` (pack on, `security.access_review_interval_days` > 0) sends `access_review.due` once per cycle to administrators and the security contact; `GET /access-reviews/due` gives the state.
- `POST /access-reviews` (`users.administer`) creates the record through a keyed create (`source_ref access_review:<due_on>`, replay-safe) and writes the snapshot as entries computed at that moment by `SigningHoldersQuery`: holders of each signing permission with attestation date and method, training status, last sign-in, external-account flag and latest credential check; people deactivated since the last review; flagged events (single-administrator requests, lapsed checks, external signers). Counts of added and removed since the previous review are fields. Cap 1000 holders.
- The reviewer records `changes_made` (required) and signs slot 1 (meaning `review`, `earlier_signer` excluded, no override). A reviewer in the reviewed set is flagged, not blocked.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Security lens (Priya Nair persona): a small plant cannot keep the reviewer out of the reviewed set, so flag it rather than block [SME]. Records lens (Walter Fontaine persona): the completed review must say what changed, even if the answer is none [SME]. A security contact who is not an administrator cannot start the review (visibility rules name baseline roles only); this is a Ruling for Owner.

## Acceptance

### REC-35-AC1: the due notice appears once and starting records the snapshot
- **Given** Alpha (synthetic) with the pack on, `security.access_review_interval_days` 90, a cycle due 2027-03-01, signers Rosalie Vance and Imani Okoye, Dana Cole deactivated on 2027-02-10, Priya Raman administrator
- **When** the job runs twice on 2027-03-01, and Priya starts the review
- **Then** one `access_review.due` notice per recipient exists, one `access_review` record exists with a `reviewed_person` entry for Rosalie and Imani (attestation date, training status, last sign-in) and a `deactivated_person` entry for Dana, `holders_count` 2, `records.accessreview.started` audited with Priya's id

### REC-35-AC2: completing the review records who reviewed and what changed
- **Given** the started record
- **When** Priya enters `changes_made` "Removed Dana Cole from the QA group" and signs slot 1, and separately tries to sign with `changes_made` empty
- **Then** the empty attempt is refused by the signing precondition, the filled one stores a signature (meaning `review`), the record closes and takes addenda only; a second person starting the same cycle at the same instant gets the same record (200), one set of entries

### REC-35-AC3: visibility, isolation and non-person actors (negative controls)
- **Given** Rosalie (technician), Nadia Cole (administrator of organization Bravo) and an automation rule acting for Alpha
- **When** Rosalie and Nadia read the record id, and the rule posts `/access-reviews`
- **Then** Rosalie and Nadia get 404 with the same body; the rule is refused 403 `regulated_action_person_only` and no record or approval-queue entry exists; control: Priya reads it, 200

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC35_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
