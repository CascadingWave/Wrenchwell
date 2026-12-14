---
id: PEN-29
title: "Qualification scoped to a basis"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R4"
status: Resolved
source: "Module K PEN-29 (Must, Run 2); CG-23; F1 G3, F4 FG6; SAF-21, 34, 35; FLT-44, 45, 47; grounding K4 PEN-29 and AM-04; open question F1 Q3"
tag: PARTIAL
decisions: ["Addendum D13", "Addendum D28", "Addendum D30", "PK2"]
owner-overlap: "PLT-18 and WOM-11 (qualification record, assignment warning, Closed in Runs 1 to 3), PEN-30 (consumes the scope), PEN-13 and PEN-35 (record and document revisions as scope targets), PEN-20 and PEN-26 (signing slots use the same query)"
screens: ["existing qualification add and edit form (extended)", "scr-idn-qualified-on (new thin list: who is qualified on X, revision N)"]
components: ["QualificationService (extended)", "IQualificationScopeRevisionPort (new, Identity.Contracts)", "app.qualification (additive columns)"]
---

# PEN-29 - Qualification scoped to a basis

## Requirement

Full source text: "**Qualification scoped to a basis.** A qualification (PLT-18) can carry: a **scope** (a document and revision, a procedure and revision, an asset class), a **role** (authorized, affected, other), structured basis values, attestation ticks, assessor, issue date, expiry and an **ended** date. A query answers "who is qualified on X, revision N". A new revision flags the need for retraining; it does not remove the qualification. **Acceptance:** the list for procedure P revision 3 differs from revision 2". Priority: Must (Run 2). Open question: F1 Q3.

## Grounding

Tag: PARTIAL.

- REUSE: the qualification record, the type table, the status calculation, the audit history, the evidence file and the 30-day expiring window. NET-NEW: scope, role, structured basis, attestations, assessor, ended date, the "who is qualified on X revision N" query, the retraining flag on a new revision.
- `app.qualification` (M004_IdentityAndAccess.generated.sql:272-290) has `status CHECK (status IN ('valid','expired','revoked'))`; M054 added `is_primary` as the precedent for an additive column (M054_PlanningR6b.sql:48, index :49); hand-written partial `Data/HandWritten/Run4PlanningR6b.cs:28`.
- `QualificationStatus.Compute` (Modules.Identity/Qualifications.cs:20): "expiring" is computed, never stored. `QualificationService : IQualificationCheck` is the service to extend.
- Revision targets that exist: `app.document` and `app.document_revision` (M009_DocumentsMetersReadings.generated.sql:27: document_id, revision_no, superseded_at) and `app.asset_class` (asset_class_id on work_order_template, M037:386). There is no procedure table; a procedure is a pack record (PEN-13, D6, built in R2).
- Module-to-module reaction pattern: `deactivationListeners` (Modules.Identity/UserAndRoleServices.cs:216).
- Tests that pin current behaviour: Tests.Integration/Identity/TeamAndQualificationTests.cs, Run2/QualificationEvidenceTests.cs, Run3/QualificationWarningTests.cs.

SAF findings for this row:

- SAF-K4-01: the M004 CHECK allows only valid, expired, revoked; code never stores expired. "Ended" is a new nullable `ended_on date`, not a new status. Ruling in this entry: revoked means withdrawn (reason in audit, takes effect at once); ended means the qualification lapsed in the normal course on a stated date (role ended, left the procedure); both keep history.
- SAF-K4-02: the record has `verified_by` (who checked) and no assessor. Ruling in this entry: assessor is the trainer or evaluator and is a new column, distinct from `verified_by`.
- SAF-K4-03: nothing hooks a document or record revision to qualifications today. A new contract (IQualificationScopeRevisionPort) is the listener seam; its callers are the document revision service (PEN-35, R5) and the pack record service (R2).
- SAF-K4-04: AM-04 text and the Closed PLT-18 entry disagree on the evidence file; code has it (Qualifications.cs LinkEvidenceAsync). The evidence file is built; this row does not rebuild it.
- SAF-K4-21: the notification type `qualification_expiring` is seeded (system-seed.json:49, template :650; NotificationContracts.cs:55) but no code emits it. This is outside PEN-29; reported to the Orchestrator as a verify-and-fix task for WOM-11 AC3, not built here.

## Design

Data (D13: additive columns on `app.qualification`, no child table; RS where noted). One new migration for the whole round (number assigned at build; hand-written SQL; lock file hash added with it). Nine nullable columns, all additive, with a hand-written partial class and `ModelBuilder` mapping in the Run 4 R6b pattern:

- `scope_kind text` CHECK in ('document','pack_record','asset_class'); `scope_ref_id uuid`; `scope_revision integer` (document revision number or pack record version); `role_code text` CHECK in ('authorized','affected','other').
- `basis jsonb` (object, at most 20 keys, scalar values; for example method, hours, trainer organization), `attestations jsonb` (array of at most 20 objects `{code, text, ticked, ticked_at}`), `assessor_user_id uuid` with FK `(org_id, assessor_user_id)` to `app.app_user`, `ended_on date`, `retraining_for_revision integer`.
- CHECKs: `ck_qualification_scope_complete` (scope_kind and scope_ref_id both null or both set; scope_revision only for document and pack_record), `ck_qualification_ended_after_issued` (ended_on >= issued_on). A record with no scope keeps today's type-level meaning unchanged. `scope_ref_id` is polymorphic and has no database foreign key; the service verifies the target exists in the same organization and that the revision exists (a foreign key cannot span two tables).
- No new table, no new retention record type (the `qualification` type already covers the columns), no change to M004.

Service:

- `QualificationService.AddAsync` and `UpdateAsync` accept and validate the new fields. `QualificationStatus.Compute` gains the computed value "ended" (ended_on on or before the site-local date) next to expired and expiring; stored status is untouched.
- `GET /qualifications/by-scope` is a query over `app.qualification` joined to users: a person is "qualified on X revision N" when scope matches, scope_revision = N, status valid, expires_on not passed and ended_on null or in the future as of the asked date. People on an older revision with `retraining_for_revision` set are returned by `state=retraining`.
- `IQualificationScopeRevisionPort.OnScopeRevisionAsync(scopeKind, scopeRefId, newRevision)` (Identity.Contracts, implemented by `QualificationService`; callers are Assets for document revisions and the pack record service). In the caller's transaction it sets `retraining_for_revision = newRevision` on every live qualification scoped to the same target with a lower revision, emits the notification `qualification_retraining_needed` (new type in system-seed.json, template as data) to the person and their supervisor, and writes the audit event. Setting a qualification for the new revision clears the flag. The qualification is never removed or made invalid by a new revision.

Endpoints (permission area.verb reused, no new verb or area, no CHECK widening):

- existing create and update routes (IdentityAccessEndpoints.cs:111-125, QualificationEvidenceEndpoints.cs) gain request fields; permission unchanged.
- `POST /qualifications/{id}/end` body `{endedOn, reason}`: `qualifications.edit`.
- `GET /qualifications/by-scope?scopeKind&scopeRefId&revision&asOf&state`: `qualifications.view`.

Audit events (three segments, module Events class and docs/audit/event-catalog.md, same transaction): `identity.qualification.ended`, `identity.qualification.retraining_flagged`, `identity.qualification.retraining_cleared`. Scope edits reuse the existing `qualification.added` and `qualification.updated` with the new fields in the old and new values. Retention: existing record type `qualification`. Protected attributes: none (people may set scope; nothing here is a signature or a pack flag).

Screens (existing patterns, ui_reviewed: auto): the qualification form gains scope, role, basis, attestations, assessor and ended date; `scr-idn-qualified-on` is a list with filter by scope kind, target, revision, state; permission key `qualifications.view`.

RS: identity and roles (who may record scope on another person) stay on the existing `qualifications.edit`; the retraining notice touches personal data and goes only to the person and their supervisors.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: an authorization to work on a procedure is judged by which revision the person was trained on; a new revision must raise a flag, not erase the record.
- Rosalie Thibodeaux [SME]: a technician who is flagged for retraining must still be able to see the work; the flag informs, it does not hide the qualification.

## Acceptance

### PEN-29-AC1: The list for revision 3 differs from revision 2

- **Given** the test_pack fixture procedure record "LOTO-Press-4" with revisions 2 and 3, Ana Broussard qualified on revision 2 (issued 2026-03-10, expires 2027-03-10, role authorized) and Ben Cormier qualified on revision 3 (issued 2026-11-02, role authorized)
- **When** `GET /qualifications/by-scope` is asked for revision 3 and for revision 2 as of 2026-11-12
- **Then** revision 3 returns Ben only, revision 2 returns Ana only, and the two lists differ

### PEN-29-AC2: A new revision flags retraining and removes nothing

- **Given** Ana Broussard qualified on revision 2 with status valid
- **When** revision 3 is approved on 2026-11-01 (the revision service calls the port in its own transaction)
- **Then** Ana's qualification is still valid and unchanged except `retraining_for_revision = 3`, `qualification_retraining_needed` is sent to Ana and her supervisor, and `identity.qualification.retraining_flagged` is written in the same transaction (a forced audit failure rolls the flag and the revision back)

### PEN-29-AC3: Invalid scope is refused (negative)

- **Given** document "Press 4 manual" with revisions 1 to 3
- **When** an administrator saves a qualification with scope_kind document, scope_revision 9, or an ended_on of 2026-02-01 for a qualification issued 2026-03-10
- **Then** the first answers 422 `qualification_scope_revision_unknown` "Document 'Press 4 manual' has no revision 9." and the second 422 `qualification_ended_before_issued`; nothing is stored and nothing is audited

### PEN-29-AC4: Ended date is computed, history kept

- **Given** Ben's qualification ended on 2026-12-31 through `POST /qualifications/{id}/end` with reason "Moved to the paint line"
- **When** the by-scope query is asked as of 2026-12-30 and as of 2027-01-02
- **Then** Ben is listed on 2026-12-30 and not on 2027-01-02 (status "ended" computed, stored status still valid), the history view shows the change, and `identity.qualification.ended` was written once

### PEN-29-AC5: Tenant isolation with a negative control

- **Given** organization A's procedure id and organization B's administrator
- **When** B calls `GET /qualifications/by-scope` with A's scope_ref_id, and separately saves a qualification of its own naming A's document id as scope
- **Then** both answer 404 with the same body as an unknown id and no A row is returned (negative control: A's administrator receives the list; a user without `qualifications.view` gets 403)

### PEN-29-AC6: Assessor is distinct from verifier, type-level records unchanged

- **Given** a qualification saved with assessor Carla Dupre and verified_by the administrator
- **When** it is read back, and separately a qualification with no scope is checked at assignment
- **Then** both people are returned as different fields, and the no-scope record behaves exactly as before (the existing Run3/QualificationWarningTests pass unamended)

## Open questions

- F1 Q3: whether a pack procedure is a document revision or a pack record. Resolved by D13 and D6: both are scope targets; the pack decides which it uses.

## Resolution (Run 9 R4)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 971dbe3 (QA, before the code; K624 amendment); code 6fe4849 (M097 and the R4 services, screens, QA repairs K624 ext, K639, K640), 2ac452f (X-Client-Operation-Id from the R4 screens, scope names, K641), 68d7aef (GET /visibility-rules/{id}).
- Suites: unit 2211/2211; structural full 1382/1386 then the 4 fixed (slice 653/653, R4 slice 85/85); integration Run9 760/760, R4 set 149/149 and 138/138 after the E2E fixes, Identity|Qualification 211/211, Assets 131/131, Imports 171/171, WorkOrders 419/419, Grants 171/171, Provisioning 30/30, Scheduling|Readiness 33/33, Isolation 1405/1406 then R9-F1 fixed at cause (K639, 11/11 with the document picker); frontend unit 1950/1950; ng build initial 598.32 kB of 600 kB; E2E run9-r4 first pass 1/3 (two product gaps: missing operation ids, scope names; then a missing GET route) then 3/3 three times, route sweep 2/2 (staff 101/109, operator 10/11, 0 errors), run9-r1..r3 + locations-r4 + assets-r4 15/15; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. People, access, external accounts and visibility are RS for Owner (Gate 5: K526-K531, K625-K641). The orchestrator closes after merge.
