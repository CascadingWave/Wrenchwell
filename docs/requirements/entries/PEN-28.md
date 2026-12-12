---
id: PEN-28
title: "Certification record and status clearance rule"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-28 (CG-22; F4 FG5, F6 HG6; FLT-28, 30; HCF-24); grounding K3.md PEN-28"
tag: NET-NEW
decisions: ["Addendum D12", "Addendum D6", "Addendum D7", "Addendum D9", "Addendum D28", "PK6"]
owner-overlap: "WOM-52 (tracking row; AM-07 points here), WOM-47 (return to service, unchanged), PEN-14 (level per type), PEN-24, PEN-25 (record_signature), PEN-37 holds (round R5 uses the same clearance check), asset timeline source"
screens: ["scr-cert-list", "scr-cert-detail (list, detail and new on the existing pattern)"]
components: ["CertificationService", "certification", "status_clearance_rule", "IStatusClearance", "TimelineSourceTypes.Certification (source registered)"]
---

# PEN-28 - Certification record

## Requirement

Full source text: "**Certification record.** A core record type (WOM-52) with: type, certifier, meaning, outcome (certified, repair unnecessary, not certified), the record it certifies, reason, time. A pack can say that a status (a vehicle hold, a return to service) **clears only when the certification record exists**, with or without an override per template. Signature level follows PEN-14"

Priority: Must (Run 2). Open question in source: none.

## Grounding

Tag: NET-NEW. WOM-52 is a tracking row with no build work; no certification table exists.

Evidence of absence (searched `Certification`, `certification`, `certifier`, `repair unnecessary` in .cs and .sql, minus SAML and X509 matches):
- Only hits: `TimelineSourceTypes.Certification = "certification"`, a planned timeline source with no registered reader (`TimelineContracts.cs:50-56`), and self-certification wording in closeout (`CloseoutService.cs:135`, `:309`; `VerificationRules.SelfCertify`).
- WOM-52 entry: "tracking row: no build work is assigned to it directly" (`docs/requirements/entries/WOM-52.md`).
- Neighbours to reuse as pattern only: `asset_status_event.signoff_ref` = signature id, written on the in_service insert (`M008:171`, `M041:67-69`, `AssetService.Status.cs:246-254`); `app.qualification` (a person's qualification, not an outcome); out-of-service flow OS3 (Closeout spec lines 111-113).

SAF findings for this row:
- SAF-28a: K says "a core record type (WOM-52)", but WOM-52 builds nothing; the certification record is wholly new and AM-07 must point to PEN-28 as the build.
- SAF-28b: the only sign-off-gated status today is the out-of-service return, enforced in code (closeout V2 and V3 `signoff_required`), not data-defined. Holds (PEN-37) are built in round R5 and will call the same check.
- SAF-28c: "signature level follows PEN-14": PEN-14 is built in round R2 (a dependency); the core has only the organization-wide `signature.part11_enabled` until then.

## Design

Data (new migration, number assigned at build; additive):
- `app.certification` (append-only record, itself a registered record type): `org_id`, `id`, `certification_type_id` (config list value, list "Certification type", filled by packs), `certifier_user_id` (composite FK `app.app_user`), `signer_actor_kind` CHECK `'user'`, `meaning_id`, `outcome text CHECK IN ('certified','repair_unnecessary','not_certified')`, `subject_type text CHECK IN ('asset','pack_record','work_order','location')`, `subject_id uuid`, `reason text NOT NULL` (required for `repair_unnecessary` and `not_certified`, optional for `certified`), `certified_at timestamptz`, `supersedes_certification_id` (composite FK, a correction is a new row), audit columns. FORCE RLS, no DELETE grant, `tg_certification_frozen` refuses every UPDATE (WW001). The subject is checked by the service for existence and visibility; the polymorphic reference has no FK, so an integration test proves a subject of another organization is refused.
- The certification is signed in the same transaction through `RecordSignatureService` (PEN-25): one `app.record_signature` row with `subject_kind = 'certification'`, `certification_id` = the new row, `slot_no = 1`. Signature level follows the PEN-14 resolver for the record type `certification`; the content is hashed and stored (PEN-19).
- `app.status_clearance_rule`: `org_id`, `id`, `record_type_id` or `subject_type` (what carries the status), `status_code` (the status that clears), `certification_type_id` (what must exist), `template_code text NULL` (override per template), `allow_override boolean NOT NULL DEFAULT false`, `effective_from`, `effective_to`, audit columns. Pack data; FORCE RLS; no DELETE; frozen except `effective_to`. Reference data (table exemption).
- Retention record type `certification` (event created, purge false, regulated, seeded in system-seed.json); a retention policy follows PEN-16 anchors when set. Table exemption for `status_clearance_rule` (reference data).

Service:
- `CertificationService.CreateAsync` calls `HumanSigner.Ensure` first (PEN-24), checks the type exists and the subject is visible, then signs and stores in one transaction. Effective certification of a subject and type = the latest row by `certified_at` (a later `not_certified` supersedes an earlier `certified`).
- `IStatusClearance.CheckAsync(subjectType, subjectId, statusCode, templateCode, actor, overrideReason)` (Work contracts): when no active rule exists for the status it answers allowed (no behaviour change); when a rule exists and the effective certification outcome is `certified` or `repair_unnecessary` it answers allowed; otherwise it refuses 409 `status_clearance_required` naming the certification type. Called by the pack record status change (round R2 service), by `AssetService.Status` for the return to service (a call before the existing sign-off code, no rule rows means no change), and in round R5 by holds (PEN-37).
- Override per template: only when the matching rule has `allow_override = true` (default false); the caller needs `records.approve`, supplies a reason of at least 10 characters, and the override writes `records.clearance.overridden` and one notice to administrators; with `allow_override = false` an attempted override is 403 `status_clearance_override_not_allowed`.
- Timeline: register a reader for the planned `TimelineSourceTypes.Certification` source so certifications appear on the asset timeline.
- Endpoints (permission area.verb): `POST /certifications` (`records.sign`, `.RequiresOperationId()`), `GET /certifications` and `GET /certifications/{id}` (`records.view`), `GET /certifications/for-subject?subjectType=&subjectId=` (`records.view`), `GET /status-clearance-rules` (`records.view`). Clearance and override ride on the existing status-change routes of their modules (additive field `clearanceOverrideReason`).
- Audit events: `records.certification.recorded`, `records.clearancerule.registered`, `records.clearance.refused`, `records.clearance.overridden`, plus `records.signature.signed`. RS: signatures, retention, audit. Screens: `scr-cert-list`, `scr-cert-detail` on the existing list and detail pattern, permission `records.view`; creation uses the signing dialog.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a vehicle with an open defect must not roll until someone certifies the repair, or certifies it was not needed; the system must not let a status skip that record [INF].
- Walter Fontaine [SME]: "repair unnecessary" is an outcome with a reason and a signature, not an empty box [INF].

## Acceptance

### PEN-28-AC1: a certification is recorded and signed
- **Given** certification type "Repair certification" from `test_pack`, a vehicle asset "Truck 14", and Eli Marsh holding `records.sign`
- **When** Eli certifies outcome `repair_unnecessary` with the reason "Reported noise was a loose mud flap, reattached" on 2026-11-16 at 14:10 America/Chicago
- **Then** one `app.certification` row and one `app.record_signature` row (`subject_kind = 'certification'`) exist, with type, certifier, meaning, outcome, subject, reason and time; the signature has version, hash and stored content; Truck 14's timeline shows the certification

### PEN-28-AC2: a status clears only with the certification
- **Given** a rule "status `released` clears only with Repair certification" for pack record type `test_pack.vehicle_hold`, no override, and a hold record in status `held`
- **When** a user moves it to `released` before any certification, and again after the certification of AC1
- **Then** the first is refused 409 `status_clearance_required` ("Repair certification is required before this status.") and the status is unchanged; after AC1 it succeeds; if a later `not_certified` certification is recorded the next attempt on a new hold is refused again

### PEN-28-AC3: override only where the rule allows it
- **Given** a second rule with `allow_override = true` for template "yard move", and the same rule without override for template "road"
- **When** a user with `records.approve` clears a "yard move" record with `clearanceOverrideReason = "Tow to shop, no road use"`, and the same is tried on a "road" record
- **Then** the first succeeds with `records.clearance.overridden` written and one notice sent; the second is refused 403 `status_clearance_override_not_allowed`; a user without `records.approve` is refused 403

### PEN-28-AC4: certification is append-only and corrected by a new row
- **Given** the certification of AC1
- **When** an owner-context UPDATE changes the outcome, and Eli records a correcting row with `supersedes_certification_id`
- **Then** the UPDATE is refused (WW001), the new row exists, the effective certification is the latest, and the first row and its signature remain unchanged

### PEN-28-AC5: level follows the record type and only people certify
- **Given** `certification` set to Part 11 level by PEN-14 and a service account, a rule and an AI actor
- **When** Eli certifies with password only, then with password and code, and each non-person actor tries
- **Then** the first is refused `signature_factor_required`, the second succeeds, and every non-person actor is refused 403 `signature_human_only` with nothing stored (and a direct insert with `signer_actor_kind = 'ai'` fails 23514)

### PEN-28-AC6: tenant isolation with a negative control
- **Given** a certification and a clearance rule of organization A, and a user of organization B
- **When** B reads them, certifies A's asset id, or clears A's hold using A's certification id
- **Then** B gets the same 404, nothing is stored, B's own holds are not cleared by A's certifications, and the A user reads them (negative control)

### PEN-28-AC7: audit in the same transaction
- **Given** AC1 and AC2
- **When** the certification is stored and a clearance is refused
- **Then** `records.certification.recorded` and `records.signature.signed` were written in the certification transaction, `records.clearance.refused` carries the rule id and certification type id, and a forced audit failure rolls the certification and signature back

## Out of scope here

Holds (PEN-37, round R5) use `IStatusClearance` but are built there. Return to service for out-of-service assets keeps its existing code path (WOM-47); the clearance check only adds a data-defined requirement when a rule row exists.

## Open questions

- None.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Owner (Gate 5). The orchestrator closes after merge.
