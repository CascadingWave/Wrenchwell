---
id: SAF-18
title: "Exception claim record (the system never decides the exception)"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-18 (F1-B); grounding G2 (SAF-18); G5 SAF-11 (incident record)"
tag: PARTIAL
decisions: ["Run 12 Addendum S5", "Run 12 Addendum S10", "Run 12 Addendum S21", "Run 12 Addendum S27", "Run 12 Addendum S30", "PEN-13", "PEN-20", "PEN-26", "PEN-42"]
owner-overlap: "SAF-17 (no-procedure list), SAF-11 and SAF-65 (R6 incident record and visibility), PEN-20 (slots), PEN-26 (separation of duties), PEN-42 (derived validity, not used: no expiry)"
screens: ["Pack record list and detail (existing generic screens, type energy_exception)"]
components: []
---

# SAF-18 - Exception claim record (the system never decides the exception)

## Requirement

**Exception claim record.** For an asset the customer believes needs no documented procedure, the pack holds an exception record that lists the eight conditions of the exception note as eight yes/no answers, who decided, the date, and a reviewer. **The system does not decide the exception.** If a safety incident (SAF-11) of type "unexpected energization or start-up" is logged against the asset, the exception record shows a warning, because condition (8) is "no accidents". The exception is shown in the audit packet.

Priority (F1 file): Should (Pack-1)

Source (F1 file): REG [V] 1910.147(c)(4)(i) Note, items (1) to (8); OSHA directive documentation paragraph; SME:WF

Open question (F1 file): Should an exception expire and need re-confirmation each year?

## Grounding

Tag: PARTIAL. REUSE: pack record type with bool fields, signature slots, retention. NET-NEW: lock on signing (S5f, built here), the incident warning, one active claim per asset.

- Field kind `bool` exists `Modules.Retention/PackRecordSupport.cs:229`; one `asset_id` per record `SQL/M089_PackRecords.sql:41`.
- User ids are not a field kind (kinds list `PackRecordSupport.cs:213-232`); signers come from slot rules `app.signature_slot_rule` and `app.record_slot_assignment` (M095:111,161).
- The system cannot decide: person-only service `PackRecordService.cs:91,124,147,189,214,295` (`EnsurePerson`).
- Warning on a new incident: `IPackRecordLifecycle` fires `ClosedAsync` and `FieldAmendedAsync` for the record that changes only (`Retention.Contracts/PackRecordContracts.cs:118-123`); a read-time join is new.
- Open question on expiry: `app.derived_validity` (M100:80) and `ValidityDeriver` (`Modules.Scheduling/ValidityDeriver.cs:30`) could expire it; ruling S10 says no expiry.
- Lock today: a signed but not closed regulated record is still editable (Addendum section 1 item 2; G5 s0 item 6).

SAF findings:
- SAF-18a: the incident record (SAF-11) is built in R6, so R1 reads it by record type code and tests with a fixture type; R6 verifies with the real type.
- SAF-18b: showing an incident warning to a viewer who may not see incidents leaks its existence (SAF-65 privacy); the warning is shown only to viewers who may view incident records.

## Design

- Pack record type `energy_exception` (family `safety_energy_control`, regulated, lock on signing, layout version 1): fields `c1`..`c8` (bool, `required_at certify`; labels "Condition n (wording supplied by the licensee or counsel)"), `decided_by` (user_ref), `decided_on` (date), `reviewer` (user_ref), `basis_note` (text), `withdrawn` (bool, default false, changeable only by addendum). Linked asset: `asset_id` (existing column). Signature slots: slot 1 meaning "decided" (signer must equal `decided_by`), slot 2 meaning "reviewed" (signer must equal `reviewer`); `decided_by` and `reviewer` must differ (422 `reviewer_same_as_decider`). Statuses: draft, decided (slot 1 signed), locked (slot 2 signed; closing; created by lock on signing).
- The system records answers and never evaluates them (no rule or code reads c1..c8); a claim with a "no" answer is stored as entered.
- One active claim per asset: creating a claim for an asset that has a locked, not withdrawn one is 409 `exception_active_exists` "This asset already has an active exception claim. Withdraw it by addendum first."
- Lock on signing (ruling S5f, generic, in `PackRecordService.SignAsync`): after the signature row is written for the type's final required slot, in the same transaction: required-at-certify check, then set `locked_at`, `locked_by_signature_id`, status `locked`, `closed_at`, copy `regulated` to `sealed_regulated`, call `IRetentionStamper` (trigger closed). From then on `PATCH` is 409 `record_locked` "This record is signed and locked. Add an addendum with a reason instead of editing it."; addenda via existing `POST /pack-records/{id}/addenda` (`pack_records.edit`); mutable data lives in entries of `post_lock` kinds. DB backstop: a trigger refuses UPDATE of `fields`, `title` and `asset_id` when `locked_at` is not null (WW001). Additive columns `pack_record.locked_at` and `locked_by_signature_id` (FK to `record_signature`). Layout validation: `lock_on_signing` only for regulated types.
- Incident warning: layout key `warning_rules: [{code incident_on_asset, record_type safety_incident, match {incident_type: unexpected_energization}, scope same_asset}]`. `GET /pack-records/{id}` returns `warnings[]` `{code, occurredOn, message}` when a matching incident exists on the asset and the caller holds the incident view right (PEN-32 record visibility); the join is read-time in Retention with no schema change. Message: "An unexpected energization incident is recorded for this asset on 2027-03-02. Review this exception." The match reads the incident type field only, never free text.
- No expiry (ruling S10); the open question (annual re-confirmation) is recorded for counsel (S30).
- Audit (same transaction): `records.packrecord.created`, `.updated`, `.status_changed`, `records.packsignature.signed`, `records.packrecord.locked` (new), `records.packaddendum.added`. Retention: pack type `energy_exception`; floor none stated (default keep, SAF-68 in R6). RS: signatures, audit, retention, isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: an exception is the customer's claim; the product keeps the eight answers, who decided, who reviewed, and warns when the record of an incident contradicts condition 8.
- Imani Broussard [SME]: no automatic "exception granted" anywhere; a person decides and a different person reviews.

## Acceptance

### SAF-18-AC1: claim recorded, decided and reviewed by two people, then locked
- **Given** Plant 1 asset "Hand grinder 12" with flag `lockout_required`, users Marcus Webb (decider) and Dana Whitfield (reviewer) with `pack_records.create`, `edit`, `sign`
- **When** Marcus creates the claim on 2027-03-01 with c1..c8 true, `decided_by` Marcus, `decided_on` 2027-03-01, `reviewer` Dana, signs slot 1; Dana signs slot 2 on 2027-03-02
- **Then** status is `locked` with `locked_at` 2027-03-02, one `record_signature` per slot at record_version 3, `sealed_regulated` true, and Hand grinder 12 leaves the no-procedure list (SAF-17)

### SAF-18-AC2: edit after lock is refused, addendum accepted (negative)
- **Given** the locked claim
- **When** Marcus sends `PATCH /pack-records/{id}` with c4 false, then adds an addendum with reason "Guard removed on 2027-06-10" setting `withdrawn` true
- **Then** the patch answers 409 `record_locked` with the exact text above and writes no audit row; the addendum is stored with reason and `records.packaddendum.added`, stored `fields` still read c4 true, and `GET /pack-records/{id}/effective` shows `withdrawn` true

### SAF-18-AC3: certify-time check names the empty answer
- **Given** a claim where c7 was left empty and slot 1 is signed
- **When** Dana signs slot 2
- **Then** the signature is refused 422 `required_fields_missing` "Complete these answers before the final signature: c7." and nothing is locked

### SAF-18-AC4: decider and reviewer must differ; only the named signers sign
- **Given** a claim with `decided_by` and `reviewer` both Marcus
- **When** it is saved, and later Luis Ortega tries to sign slot 2 of a valid claim naming Dana
- **Then** the save is 422 `reviewer_same_as_decider`; Luis's signature is refused 403 `not_slot_signer`

### SAF-18-AC5: incident warning, shown only to those who may view incidents
- **Given** a fixture incident of type unexpected_energization on Hand grinder 12 occurred 2027-03-02 (the real incident type arrives in R6), a safety coordinator with incident view and a technician without it
- **When** each opens the claim
- **Then** the coordinator sees the warning "An unexpected energization incident is recorded for this asset on 2027-03-02. Review this exception."; the technician sees no warning and no hint of it; the claim itself is not changed or invalidated by the incident

### SAF-18-AC6: isolation with negative control
- **Given** Alpha's claim, an Alpha user outside Plant 1 and a Bravo administrator
- **When** each calls `GET /pack-records/{id}`
- **Then** both get 404 with the unknown-id body; NC1 (Alpha Plant 1 user, 200) and NC2 (Alpha creates a claim, 201)

### SAF-18-AC7: audit in the same transaction, concurrent signing
- **Given** two signers submitting slot 2 in the same second, and a case with the audit writer failing during the lock
- **When** both run
- **Then** exactly one signature and one `records.packrecord.locked` row exist, the second request gets 409 `slot_already_signed`; in the failing case no signature, no lock and no status change persist

### SAF-18-AC8: automation cannot create or sign a claim
- **Given** a rule, an AI service account and an import
- **When** each tries to create or sign an `energy_exception`
- **Then** each is refused with the named person-only refusal and `records.regulatedaction.refused` is audited with the actor kind

## Deferred

- End-to-end with the real `safety_incident` record type and the privacy rules (SAF-11, SAF-65): R6 verifies; R1 proves the join with a fixture type.
- Whether an exception should expire yearly: open question for counsel (S30); nothing built.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
