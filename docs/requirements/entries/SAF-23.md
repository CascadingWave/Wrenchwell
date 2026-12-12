---
id: SAF-23
title: "AI limits on procedures: the person-only guard on regulated safety records"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-23 (F1-B); grounding G2 (SAF-23), G1 (SAF-71)"
tag: PARTIAL
decisions: ["Run 12 Addendum S6", "Run 12 Addendum S27", "F1 DI2", "F1 DI4", "F1 DI6", "AIF-08", "PD11", "PEN-24", "PEN-39", "Run 9 Addendum D9", "Run 9 Addendum D30"]
owner-overlap: "SAF-71 (R6 verifies the whole guard end to end), PEN-24 (people only sign), PEN-39 (protected attributes), SAF-16 and SAF-19 (document revisions), SAF-47..53 (R2 permit verbs use the guard), AIF-14 (not built)"
screens: []
components: []
---

# SAF-23 - AI limits on procedures: the person-only guard on regulated safety records

## Requirement

**AI limits on procedures.** AI never writes, drafts, edits, summarizes as authoritative, classifies or approves an energy control procedure, a permit or a regulated inspection record. Document Q&A (AIF-14) answers about lockout, SDS or PPE only by quoting the current revision with a link, never with its own steps. The audit row of any procedure revision never carries actor type AI. A person confirms any defect class. **Acceptance:** Given an AI service account, when it calls the create or edit action on a procedure revision, then the call is refused and logged.

Priority (F1 file): Must (Pack-1)

Source (F1 file): DEC DI6, DI2, DI4; CORE AIF-08, AIF-14, PD11; PLT-22 (actor type); SME:WF, IB

Open question (F1 file): none

## Grounding

Tag: PARTIAL. REUSE: person-only guards for pack records and protected attributes, the audit actor kind. NET-NEW: a guard on document revision create, edit and approve, a shared named refusal with audit, and the document Q&A limit (feature not built).

- Pack records: `PackRecordSupport.EnsurePerson()` "AI, imports, rules and service accounts never create, change, sign or close a pack record" `Modules.Retention/PackRecordSupport.cs:100-104`, called at `PackRecordService.cs:91,124,147,189,214,295`; DB backstop `record_signature.actor_kind` human (M089 header).
- Protected attributes: `ProtectedAttributeGuard.EnsurePerson` `BE/Wrenchwell.SharedKernel/ProtectedAttributeGuard.cs:9-31` (`Allowed = [ActorKind.User]`, 403 `protected_attribute_person_only`).
- Documents path has no guard: no `EnsurePerson` or `ActorKind` in `Modules.Assets/Documents.cs`; `AssetAccess.IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind)` where `IsEvaluated` is `User or ServiceAccount` (`SharedKernel/Core.cs:78`, `AssetAccess.cs:19`), so a service account with `documents.create` or `approve` is stopped only by the person-only `approved_by` FK (M099:233), which surfaces as a database error.
- Refusal audit precedent: `refusals.WriteAsync` `QualificationRequirements.cs:336`, `Audit/RefusalAudit.cs:29` (`records.signature.refused`), `RefuseAi` `Modules.Scheduling/PmScheduleSupport.cs:770-775`; actor kind on every audit row `audit.audit_event.actor_kind` (M046:104, `AuditWriter.cs:117`).
- Rules: allow-list `notify, assign, set_field, create_work_order` (M055 CHECK `:132`), refusal `denied_regulated` `Modules.Automation/AutomationEvaluator.cs:357`, unknown subject types treated as regulated `:99-100`.
- AIF-08, AIF-14, PD11 not found in code; no AI module under `backend/src`.

SAF findings:
- SAF-23a: F1 cites PLT-22 for the actor type; PLT-22 is the append-only audit service, which records the kind and does not decide.
- SAF-23b: the documents path does not meet the acceptance ("AI service account calls create or edit, refused and logged").
- SAF-23c: AIF-08, AIF-14, PD11 are not core rows or code in this repo.

## Design

Foundation for ruling S27 (the same guard serves R2 to R6):
- One shared guard `RegulatedActorGuard` in `SharedKernel` beside `ProtectedAttributeGuard`: `Ensure(actor, subjectKind, action)` allows only `ActorKind.User`; any other kind throws 403 `regulated_action_person_only` "Only a person can do this on a regulated safety record." The subject kinds are registered in one list (`RegulatedSubjects`): `document_revision` (kinds with `regulated: true` in `document_kinds`), `pack_record` (already via `EnsurePerson`, delegating here), `permit` (issue, sign, cancel, close, wired in R2), `lockout_record`, `incident`, `certification`, `retention_floor_acknowledgment`. A structural test fails when a registered subject's service method has no guard call.
- Refusal audit: before throwing, the guard writes `records.regulatedaction.refused` through the existing refusal writer in its own short transaction (so it survives the refusal), with subject kind, action, reason `human_only`, `actor_kind` and the target id; the audit row of any regulated revision never carries actor type `ai` because no AI write can occur.
- Documents: `DocumentService.AddRevisionAsync`, `SaveDraftAsync` (edit), `ApproveAsync`, `SetApprovalAsync` and the `/procedures` create call the guard when the document's kind is regulated; documents of other kinds (manuals uploaded by an integration) keep today's behaviour. The `approved_by` FK stays as the database backstop.
- Rules and imports: no change to the rule allow-list (notify, assign, set_field, create_work_order); the pack's record types and document kinds register as regulated so the automation facts refuse non-notify actions (`denied_regulated`). An import batch cannot touch a regulated kind or the `lockout_required` flag (protected attribute, SAF-17): refused 403 with source `import_batch` audited.
- Document Q&A (AIF-14, PD11): the feature is not built. Recorded as "limit recorded, nothing to enforce yet": a structural test asserts no project under `backend/src` references the document read path from an AI actor, and the limit text is written into the module charter section of the spec; when AIF-14 lands, its answers quote the current approved revision with a link (a person's check, S30).
- No new tables or routes. Audit: `records.regulatedaction.refused`. Retention: audit records only. RS: audit, identity (actor kinds), signatures (the approval is person-only), export (none).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Imani Broussard [SME]: make "AI never writes" a failing test, not a policy sentence; the audit chain proves it by the actor kind.
- Walter Fontaine [SME]: a technician pasting an AI paraphrase into a comment is not a procedure; the procedure screens say the written revision is the authority.

## Acceptance

### SAF-23-AC1: an AI service account is refused and logged (source acceptance)
- **Given** a service account "ai-assistant" with `documents.create`, `documents.edit` and `documents.approve` at Plant 1, actor kind `ai`
- **When** on 2027-03-05 it calls `POST /procedures`, then `POST /procedures/{id}/revisions` for "LOTO-PRESS-3", then approves a draft revision
- **Then** each call answers 403 `regulated_action_person_only` "Only a person can do this on a regulated safety record."; no document, revision or signature row is written; three `records.regulatedaction.refused` rows exist with `actor_kind` ai, subject_kind document_revision and reason human_only

### SAF-23-AC2: a rule, an import and a service account cannot sign or change flags (negative)
- **Given** a rule whose action tries to approve a procedure revision, a nightly import row that sets `lockout_required`, and an API key (service account actor kind) calling the sign route of a locked exception claim
- **When** each runs
- **Then** the rule action is refused `denied_regulated`; the import row is refused 403 `protected_attribute_person_only` with source `import_batch`; the API key call is 403 `regulated_action_person_only`; nothing changes in the database and each refusal is audited with its actor kind

### SAF-23-AC3: non-regulated documents are untouched
- **Given** an integration service account uploading a manual PDF as a document of kind "manual" (not regulated)
- **When** it creates a revision
- **Then** the call succeeds as today (201); the guard is not applied to kinds without `regulated: true`

### SAF-23-AC4: audit written in its own transaction; actor kind never ai on a regulated revision
- **Given** the refusal path of AC1 and a database inspection of every `audit_event` row whose entity is a regulated document revision or pack record
- **When** the suite scans them after the AC1 and AC2 runs
- **Then** the refusal rows exist even though the main transaction rolled back, and no non-refusal row has `actor_kind` ai, rule or service_account

### SAF-23-AC5: isolation with negative control
- **Given** refusal audit rows of Alpha and a Bravo auditor
- **When** Bravo's auditor searches the audit log for `records.regulatedaction.refused`
- **Then** no Alpha row is returned; NC1 (Alpha auditor sees the three rows) and NC2 (a person at Alpha creates a revision, 201)

### SAF-23-AC6: Q&A limit recorded
- **Given** the repository without an AI answering module
- **When** the structural test `NoAiPathToRegulatedWritesTests` runs
- **Then** it passes with the note "limit recorded, nothing to enforce yet" for document Q&A, and fails if any project references the regulated document write path with an AI or rule actor

## Deferred

- Document Q&A answers about lockout, SDS or PPE (AIF-14): the feature is not built; no Q&A to constrain yet (ruling S27).
- Wiring of the guard to permit issue, sign, cancel and close (R2), lockout and incident records (R5, R6): the guard and subject list are built here; those rounds add the calls and R6 verifies.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Document Q&A (AIF-14) is not built: limit recorded, nothing to enforce yet (structural test, F548). The orchestrator closes after merge.

- Disposition marker: live-auth-owed - the refusal of AI, rule, import and sync actors is proven by integration and structural tests only; no AI feature exists to exercise it live (AIF-14 not built).
