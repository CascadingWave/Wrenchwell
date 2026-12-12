---
id: REC-50
title: "Addenda only, no reopen, no automated close"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-50; grounding G3 (REC-50); Addendum PD2, PD10, PD11"
tag: REUSE
decisions: ["PD2", "PD10", "PD11", "PD28", "S5f", "S27", "RR2"]
owner-overlap: "REC-11 (edit freeze, R1), REC-03 (per-type level, R1), REC-21 (only people sign, R2), REC-39 (audit follows the record, R3)"
screens: ["pack-records/:id (locked notice and addendum path)", "admin/record-types/:code/signature-levels"]
components: ["pack record types regulated true with lock_on_signing layouts (data)", "optional layout key addendum_signature (M291: record_signature.pack_record_addendum_id, subject kind pack_record_addendum, content schema addendum_v1)", "PackRecordService (UpdateAsync, ChangeStatusAsync, ReopenAsync, AddAddendumAsync)", "PackRecordSignatureLevelService", "RegulatedActorGate.SealedRefusalAsync", "RegulatedSubjects.RecordTypeLevel (new)"]
---

# REC-50 - Addenda only, no reopen, no automated close

## Requirement

A record type the customer marks as Part 11 style (REC-03) is closed by a human signature and then takes addenda only. It cannot be reopened. A rule (PLT-58), import, API key or AI cannot sign, close, reclassify or reopen it. Acceptance (F3): an edit of a closed record is refused and the addendum path is offered; the audit shows the actor type of each attempt. Priority: Must (Pack-1). Source: WOM-30; WOM-31; PD20; PLT-58; DI2; S11 11.10(e); SME:WF.

## Grounding

Tag: REUSE with two audit gaps found on disk. Re-read on main 6bc2978c.

- A regulated or addenda-only type locks at its final signature; further edit answers 409 `record_locked` with the text "Add an addendum with a reason instead of editing it" (`Retention/PackRecordService.cs:361,919`; `Retention.Contracts/PackRecordR12Contracts.cs:22`). Status out of closing: 409 `record_sealed_regulated` with ONE refusal row per attempt (:425-428). Reopen refused the same way (:594-599). Addendum with reason (:1116-1160). Non-person actors refused with `records.regulatedaction.refused` (`PackRecordR12Support.cs:312-321`, `RegulatedActorGuard`).
- Gap 1: a PERSON's edit of a locked record writes no audit row (:361), so "the audit shows the actor type of each attempt" is true only for non-persons there.
- Gap 2: `PackRecordSignatureLevelService.SaveAsync` and `ApproveAsync` refuse a non-person with 403 `ActorNotAllowed` and no audit row (`Retention/PackRecordLevels.cs:44-90`); "reclassify" is the level change.
- Per-type level is built and effective-dated: a stricter level starts at once, a lower one is proposed and approved by a different person (`PackRecordLevels.cs:44-90`, M091).

## Design

- Data: every Pack D record type is `regulated: true` with a layout `lock_on_signing true` and a default `signature_level`; the customer may raise at once and lower with a second person. No code for the types.
- Code (small): one `records.regulatedaction.refused` row (action `edit`, code `record_locked`, actor kind, source, record type) in its own unit before `Locked()` is thrown, one row per attempt; one refusal row for a non-person on level change or approval (subject kind `record_type_level`, added to `RegulatedSubjects.All` and its pin). Refusal codes and statuses stay as they are.
- Signed addendum (the R1 pointer for REC-11, "signed too if the record type requires it"): optional layout key `addendum_signature {required, meaning}`, default off. For such a type the addendum route also takes the ceremony fields, and the addendum and a `record_signature` row of subject kind `pack_record_addendum` (content schema `addendum_v1`, `sha256-jcs`, DB-clock time) are written in one transaction (M291 adds the column and the subject kind). Without the ceremony: 422 `addendum_signature_required`, nothing stored. The signed record and its signatures are untouched. Deferrable with a reason if the schedule threatens (ruling for Owner).
- Tests re-point the Run 12 patterns at the Pack D types.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): a technician who finds a typo after signing needs the addendum path named in the refusal, which the built text does [SME]. Inspector lens: a refused attempt with no row is an attempt nobody can show; the added rows close that gap. A sole administrator cannot lower a level alone (built); that is a conservative ruling for Owner (RS).

## Acceptance

### REC-50-AC1: edit of a closed record is refused with the addendum path and an audit row
- **Given** Lakeview Plant (Alpha), a signed and locked record of a Pack D type, and Dana Ortiz with `pack_records.edit`
- **When** Dana edits a field of the record
- **Then** the call is refused 409 `record_locked` with the text offering an addendum, nothing changes, and one `records.regulatedaction.refused` row names action `edit`, code `record_locked`, actor kind `user` and the record type

### REC-50-AC2: no non-person can close, reopen, edit or reclassify (negative control)
- **Given** an API key, a service account, an automation rule, an import batch and an AI-kind actor, each acting for Alpha, a closed record and a record type at level `part11`
- **When** each tries to move the status, reopen, add an addendum and change the signature level of the type
- **Then** each call is refused (`regulated_action_person_only` or `ActorNotAllowed`), exactly one refusal row per attempt names the actor kind and source, no record, level row or status changed, and no approval queue entry exists

### REC-50-AC3: a person's reopen and status move are refused; a type that needs a signed addendum signs it
- **Given** a closed record of a Pack D type, Dana Ortiz with the edit verb, and a second type whose layout has `addendum_signature {required: true, meaning: review}` at level `part11`
- **When** Dana reopens the first record and moves its status out of the closing status, then adds an addendum to the second record without and then with her password and second factor
- **Then** the reopen and the status move are each refused 409 `record_sealed_regulated` with one refusal row each; the addendum without the ceremony is refused 422 `addendum_signature_required` and nothing is stored; with the ceremony one addendum and one signature of subject `pack_record_addendum` are stored in one transaction, the signature verifies, `records.packaddendum.signed` is audited, and the record's own signatures and hash are unchanged

### REC-50-AC4: lowering the level needs a different administrator (sole-administrator case)
- **Given** Ravi Menon, the only administrator with `pack_records.administer`, and a type at level `part11`
- **When** Ravi proposes `simple` effective tomorrow and tries to approve his own proposal
- **Then** the proposal is stored unapproved with the built level-proposed audit row, the approval is refused (the proposer cannot approve), the level stays `part11`; raising to `part11` from `simple` starts at once with no approval

### REC-50-AC5: replay and tenant isolation
- **Given** the final signature of a slot sent twice at the same instant, a signed addendum call sent twice with one operation id, and Nadia Cole (Bravo administrator)
- **When** the calls arrive, and Nadia tries to raise, lower or approve Alpha's type level, edits Alpha's locked record and signs an Alpha addendum
- **Then** one slot signature exists and the other call answers 409 `already_signed`; the doubled addendum call stores one addendum and one signature; Nadia gets the unknown 404 on each and no Alpha row is written or changed

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC50_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
