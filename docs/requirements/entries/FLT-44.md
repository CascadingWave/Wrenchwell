---
id: FLT-44
title: "Periodic inspector qualification record"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-44 (F4-F); FG6; grounding G4 (FLT-44)"
tag: PARTIAL
decisions: ["FL1", "FL14", "FL20", "FL26", "FLD3"]
owner-overlap: "PLT-18 (qualification, Closed), PEN-29 (scoped qualification, basis, attestations, assessor, ended), AST-19, SAF-34 (same family), FLT-36/37/40 (who is named on the report), FLT-47 (retention of this evidence)"
screens: ["Pack records (existing generic list and detail)", "Qualification types (existing admin screen)"]
components: []
---

# FLT-44 - Periodic inspector qualification record

## Requirement

**Periodic inspector qualification record.** A qualification type "Periodic vehicle inspector" on the person (PLT-18). Fields: person (employee, or an outside inspector entered by name and entity); basis, one of: (a) completed a Federal- or State-sponsored training program, or holds a certificate from a State or Canadian Province that qualifies the person to perform commercial motor vehicle safety inspections; (b) a combination of training or experience totaling at least 1 year, with the kind of experience (manufacturer or similar commercial training program; mechanic or inspector in a carrier or provider maintenance program; mechanic or inspector at a commercial garage or fleet leasing company; inspector for a State, Provincial or Federal government); two attestation ticks (understands the inspection criteria and can identify defective components; has mastered the methods, procedures, tools and equipment), who assessed, date; the evidence document. The pack checks that a basis, the evidence and the assessor are present and **does not judge whether the experience is adequate**. Extension point: PLT-18, AST-19. **CORE GAP FG6** (PLT-18 holds type, evidence and expiry only).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.19(a)(1) to (3)(ii)(D); CORE PLT-18, D6; SME:TB, WF

Open question (F4 file): Is evidence needed for an outside garage's inspectors? 396.19(a) covers inspections under 396.17(d) and (e). (counsel)

## Grounding

Tag: PARTIAL. REUSE: qualification storage (`app.qualification`: scope, basis jsonb, attestations jsonb, assessor, ended_on), the evidence file, pack records with lock, addenda, signature and links. NET-NEW (additive): a per-type basis schema read from pack data, the type flags `requires_evidence` and `requires_expiry` from pack data, and a pack record type that also holds an outside inspector who has no login.

- Scoped columns exist: `app.qualification` basis, attestations, assessor_user_id, ended_on (M097_PeopleAccessPackFlags.sql:17-25); evidence file and `RequiresEvidence` older (M004_IdentityAndAccess.generated.sql:272-289).
- Save path validates basis as named scalar values and attestations as `{code, text, ticked}`: Identity/QualificationsR4.cs:30, :122, :146.
- The pack handler creates the type with `RequiresExpiry = false, RequiresEvidence = false` and reads only max_validity keys: Identity/PackQualificationRequirements.cs:75-94.
- `qualification.user_id uuid NOT NULL` with an FK to app_user (M004:513); an outside inspector has no home. `external_account` (PEN-33, M097:176-181) is a login, not a name.
- Subject scope kinds are only document, pack_record, asset_class (Contracts/IdentityR4Contracts.cs:69-72); this type is a plain unscoped type (`ck_qualification_scope_complete` allows null scope).
- Not found: `basis_schema`, `basis_values`, `required_basis` anywhere in Identity, Packs.Contracts or the seed.

Findings:
- F4-FLT-44a: "PLT-18 holds type, evidence and expiry only (FG6)" is stale; PEN-29 (Run 9) added the columns. What is still missing is the per-type definition of required basis keys and ticks.
- F4-FLT-44b: "an outside inspector entered by name and entity" cannot be a qualification row (user_id NOT NULL). Ruling FL20 gives the answer: the evidence is a pack record type, which can hold the name and entity as text.
- F4-FLT-44c: no qualification scope is needed for this type.

## Design

- Two parts, one shape. (1) The qualification type `periodic_vehicle_inspector` (pack data under the existing `qualification_requirements` manifest key, item `qualification_type`), used for the person-linked check at assignment and signing (FLT-46). (2) The pack record type `periodic_inspector_evidence` (regulated, signature level one slot, lock on signing, addenda only), which holds the evidence for an employee or an outside inspector. Both are manifest data loaded by the Run 12 loader; no branch on the pack id in core code (FL1).
- Handler extension (additive, Identity module, generic): `PackQualificationRequirements` also reads from `qualification_type` the keys `requires_evidence`, `requires_expiry`, `ends_on_deactivation` (used by FLT-47) and `basis_schema`: `{ allowed_values: {basis: [...], experience_kind: [...]}, required_keys: [...], required_attestation_codes: [...], assessor_required: true }`. `QualificationsR4.ScopeOfAsync` validates a save against the schema by data and refuses 422 `qualification_basis_incomplete` naming the missing key, tick or assessor. New columns on the qualification type table: `basis_schema jsonb` and `ends_on_deactivation boolean NOT NULL DEFAULT false` (new migration, number assigned at build; additive).
- Content (structure only, no standards text, FL1, FL14): basis values `program_or_certificate` and `training_or_experience`; experience kinds `manufacturer_or_commercial_program`, `carrier_or_provider_maintenance`, `commercial_garage_or_leasing`, `government_inspector`; attestation codes `understands_criteria` and `mastered_methods`. Labels are short names only; every label carries the pack `unverified` marker until the 396.19 read gate closes (FL26, an owed human check). The citation sits in the `citation` field only (tripwire exempt).
- Pack record layout `periodic_inspector_evidence`: fields `person_kind` (choice employee or outside, required), `employee` (user_ref), `outside_name` and `outside_entity` (text), `basis` (choice), `experience_kind` (choice), `experience_summary` (text, free, never judged), `attest_understands` and `attest_mastered` (bool, `must_be_true` at sign), `assessor_name` (text, required) and `assessed_on` (date, required), `evidence_document` (document_ref, required), `ended_on` (date; set only by addendum, see FLT-47). Conditional requirement `required_when` (field, equals) is small additive layout data: employee required when person_kind is employee, outside_name and outside_entity required when outside. Required fields are enforced at signing (S5e): the pack checks presence only.
- Link to the person: for an employee the record carries a `pack_record_link` of kind `qualification` to the person's qualification row (the link kind list is widened additively in the new migration; the existing `records.packlink.added` event covers the write). The qualification row is created through the existing route; the evidence record is created through the existing pack record route.
- Endpoints (all existing): `POST /users/{id}/qualifications` (`qualifications.create`, multipart evidence); `PUT /qualifications/{id}` (`qualifications.edit`); `POST /pack-records` (`pack_records.create`, requires operation id); `POST /pack-records/{id}/sign` (`pack_records.sign`); `POST /pack-records/{id}/addenda` (`pack_records.edit`). No new route.
- Person-only: the record type is regulated with a layout, so the Run 12 guard refuses AI, rule, import and sync actors with 403 `regulated_action_person_only` (RS: roles, signatures).
- Audit (existing names): `identity.qualification.created`, `records.packrecord.created`, `records.packsignature.signed`, `records.packrecord.closed`, `records.packaddendum.added`, `records.packlink.added`, `records.regulatedaction.refused`; same transaction as the change.
- Retention: record type `periodic_inspector_evidence` anchored on `qualification.ended` +12 months (FLT-47, FL6). Protected attributes: the basis schema and requirement settings change only through the approval path (FL3).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the shop must be able to show who inspected and on what basis; the product records the basis the shop states and never decides whether it is enough.
- Walter Fontaine [SME]: an outside garage's inspector is a name and an entity on a signed record, not a made-up login; the open counsel question stays open.

## Acceptance

### FLT-44-AC1: a qualification with basis, ticks, assessor and evidence is saved (source acceptance)
- **Given** organization Alpha with the Fleet pack on at Depot North (America/Chicago) and Dana Whitfield holding `qualifications.create` at Depot North
- **When** on 2027-02-08 Dana saves, for employee Luis Ortega, a "Periodic vehicle inspector" qualification with basis `training_or_experience`, experience kind `carrier_or_provider_maintenance`, both ticks set, assessor "Rene Gautreaux", assessed 2027-02-05 and an evidence PDF
- **Then** the qualification is saved, the type is flagged evidence-required, the history shows the values as entered, and no field is judged for adequacy

### FLT-44-AC2: missing basis, tick, assessor or evidence is refused (negative)
- **Given** the same type and Dana
- **When** Dana saves a qualification for Luis with no basis value (or with one tick unset, or no assessor, or no evidence file)
- **Then** the request answers 422 `qualification_basis_incomplete` with the message naming the missing item ("Choose a basis", "Tick: has mastered the methods, procedures, tools and equipment", "Name who assessed", "Attach the evidence document"), and no row is written

### FLT-44-AC3: an outside inspector is a name and an entity on the evidence record
- **Given** Gulf Coast Truck Repair, an outside garage, and Dana with `pack_records.create` at Depot North
- **When** Dana creates a `periodic_inspector_evidence` record with person_kind `outside`, outside_name "Ana Pellegrin", outside_entity "Gulf Coast Truck Repair", basis `program_or_certificate`, both ticks, assessor "Rene Gautreaux", assessed 2027-02-05, an evidence document, and signs it on 2027-02-08
- **Then** the record is locked, no `app_user` or qualification row is created, and signing with person_kind `outside` but an empty outside_entity answers 422 `required_field_missing` naming "outside_entity"

### FLT-44-AC4: the product never certifies adequacy, and AI never signs
- **Given** a draft evidence record whose experience_summary reads "6 months at a tire shop"
- **When** Dana signs it, and separately when an API key (service account) and an AI actor each call sign
- **Then** Dana's signing succeeds (the pack checks presence only; no "compliant" or "qualified" string appears in the response or screen, which say "recorded" and "basis stated"); the service account and the AI call each answer 403 `regulated_action_person_only` with one `records.regulatedaction.refused` row carrying the actor kind

### FLT-44-AC5: a locked evidence record changes only by addendum
- **Given** the signed record of FLT-44-AC3
- **When** Dana edits `assessor_name` with PATCH, then adds an addendum correcting it to "Rene Gautreaux Jr." with reason "Name spelled wrong on the form"
- **Then** the PATCH answers 409 `record_locked`, the addendum is written with old and new value and `records.packaddendum.added`, and the original field value stays visible beside it

### FLT-44-AC6: tenant isolation with a negative control
- **Given** Alpha's evidence record and qualification, and an administrator of organization Bravo, and a user of Alpha with rights only at Depot South
- **When** Bravo's administrator calls `GET /pack-records/{id}` and the Depot South user calls the same id
- **Then** both get 404 with the unknown-record body and no row; negative control NC1 (Alpha's Depot North user lists and sees the row) and NC2 (Alpha's Depot North user adds an addendum, 200)

## Deferred

None for the server and web. Whether an outside garage's inspectors need evidence at all (396.19(a)) is the F4 open question for counsel (FL30), recorded, not asked.
