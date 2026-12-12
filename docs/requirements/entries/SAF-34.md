---
id: SAF-34
title: "Energy control roles and training certification (authorized, affected, other)"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-34 (F1-D); CG-G3; grounding G2 (SAF-34)"
tag: REUSE
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S9", "Run 12 Addendum S14", "PEN-29", "AM-04", "PLT-18"]
owner-overlap: "PLT-18 and PEN-29 (scoped qualifications, Closed with AM-04), SAF-21 (task completion writes the record), SAF-35 (warning), SAF-27 (R3 reads the authorized set), SAF-36 (R4 truck operator)"
screens: ["Qualified on (existing)", "Qualification certificate print page"]
components: []
---

# SAF-34 - Energy control roles and training certification (authorized, affected, other)

## Requirement

**Energy control roles and training certification.** Each person can be recorded, per procedure (or procedure family), as **authorized**, **affected**, or **other**. A training record holds: employee name, dates of training, trainer, the procedure revision trained on, and an optional document. The record is the training certification and can be printed. Extension point: PLT-18 qualification record. **CORE GAP G3** (a qualification scoped to a document and revision).

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(b) definitions of authorized and affected employee, (c)(7)(i)(A) to (C), (c)(7)(iv); OSHA directive training certification paragraph; CORE PLT-18, WOM-11; SME:WF

Open question (F1 file): none

## Grounding

Tag: REUSE (the printable certificate is the only unproven piece). PLT-18 carries the scoped training record; this round adds data, matching (in SAF-35) and the print page.

- `app.qualification` gained `scope_kind IN ('document','pack_record','asset_class')`, `scope_ref_id`, `scope_revision`, `role_code IN ('authorized','affected','other')`, `basis jsonb`, `attestations`, `assessor_user_id` (trainer), `ended_on`, `retraining_for_revision` `SQL/M097_PeopleAccessPackFlags.sql:17-31`; the training date is `issued_on`; the optional document is the evidence file (`QualificationEvidenceEndpoints.cs`).
- Query "who is qualified on X revision N": `GET /qualifications/by-scope` `PeopleAccessR4Endpoints.cs:27`; screen `qualified-on.ts` at `admin/identity/qualified-on` (`app.routes.ts:122`).
- Print: not found by `print|export|certificate` in the qualification endpoints.
- External trainer: `assessor_user_id` is a user FK; an outside trainer's name goes in `basis` (jsonb).
- Scope and role are stored but not evaluated at assignment or signing: `CheckAssignmentAsync` `Modules.Identity/Qualifications.cs:277-300` (see SAF-35).

SAF findings:
- SAF-34a: F1 says PLT-18 "holds type, evidence, expiry only"; out of date (AM-04, M097).
- SAF-34b: WOM-11 is cited as the extension; it only warns by type (SAF-35 fixes the matching).
- SAF-34c: "per procedure family" is the `asset_class` scope or one qualification per procedure; there is no family entity.

## Design

- Data: manifest `qualification_requirements` (SAF-14) declares the qualification type `energy_control_training` (name, `role_codes` authorized, affected, other, `scope_kinds` document, `expires` none, `evidence` optional) when the organization has none with that code; the shipped structure contains no trainer or period text. A training record is a `qualification` row with scope document and revision, trainer (`assessor_user_id` or `basis.trainer_name`), `issued_on`, optional evidence document; created directly (`POST /qualifications`, existing) or by completing a retraining task (SAF-21).
- Recording a person as authorized, affected or other per procedure: the same record with `role_code`; changing the role writes a new qualification and ends the old (`ended_on`), never edits history.
- Print: `GET /qualifications/{id}/certificate` (the verb of the existing qualification view route) returns a printable page `admin/identity/qualifications/:id/print`: employee name, role, procedure (identifier and title), revision trained on, date, trainer, evidence document name; audited `identity.qualification.certificate_printed`. It states "Training record" and never "certified compliant".
- No schema change. Audit: existing qualification events and `identity.qualification.certificate_printed`. Retention: qualification type as built (no stamp, default keep; SAF-68 R6 verifies "none stated"). RS: audit, isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the record is the training certification; it must show the revision and the date, and an auditor must be able to print it.
- Rosalie Thibodeaux [SME]: the authorized flag must be visible to the planner without opening a report.

## Acceptance

### SAF-34-AC1: training record per procedure and revision, printable (source acceptance)
- **Given** procedure "LOTO-PRESS-3" revision 3 and Eva Park holding `qualifications` create at Plant 1
- **When** on 2027-04-20 she records Luis Ortega as authorized, trained on revision 3 by trainer Eva Park, with an attendance sheet attached, and opens the certificate page
- **Then** the qualification shows scope document, scope_revision 3, role authorized, issued_on 2027-04-20, trainer Eva Park; the page shows employee, role, procedure, revision 3, date, trainer and the document name; `identity.qualification.certificate_printed` is audited; `GET /qualifications/by-scope` lists Luis for revision 3

### SAF-34-AC2: outside trainer and role change keep history
- **Given** Ana Ruiz authorized on revision 2 and an outside trainer "R. Morales, Safety Training Co."
- **When** her role is changed to affected on 2027-05-03 with trainer name in basis
- **Then** a new qualification (affected) exists, the authorized one has `ended_on` 2027-05-03 and is not deleted, and both print

### SAF-34-AC3: invalid scope refused (negative)
- **Given** a request naming role "supervisor" and another naming a document of organization Bravo
- **When** each is posted
- **Then** the first is 422 `role_code_invalid` (authorized, affected, other only); the second is 404 for the foreign document; nothing is written

### SAF-34-AC4: tenant and site isolation with negative control
- **Given** Alpha's records and a Bravo administrator
- **When** Bravo requests the certificate page of Alpha's qualification id and lists by scope
- **Then** 404 with the unknown-id body and an empty list; NC1 (Alpha user with view prints it, 200) and NC2 (Alpha creates a record, 201)

### SAF-34-AC5: audit in the same transaction
- **Given** a print request with a forced audit failure
- **When** it runs
- **Then** no page is returned; on success one `identity.qualification.certificate_printed` row names user and qualification

## Deferred

None. The retention default (none stated) is verified in R6 (SAF-68).

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
