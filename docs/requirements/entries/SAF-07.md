---
id: SAF-07
title: "PPE hazard-assessment certification"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-07 (crosswalk line 29 'SAF-07 (kept)'); core rows PMS-22, WOM-30; no core gap id (G4 report: none)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S5", "Run 12 Addendum S20", "Run 12 Addendum S22", "Run 12 Addendum S23", "Run 12 Addendum S27", "Run 12 Addendum S30", "F1 SFD6", "F1 SFD7"]
owner-overlap: "SAF-68 retention (keep by default), SAF-71 person-only, SAF-69 packet, SAF-70 dashboard, SAF-62 PPE training, PEN-13 regulated pack records, PEN-10 review task"
screens: []
components: []
---

# SAF-07 - PPE hazard-assessment certification

## Requirement

Full source row text (verbatim):

| SAF-07 | **PPE hazard-assessment certification.** A record holds: the workplace evaluated (a site or area), the person certifying, the date(s) of the assessment, and the title "certification of hazard assessment"; an attached document is allowed. Regulated record: addenda only. A reassessment date is an **admin-set reminder** labelled "customer policy"; the source collected has no interval. Extension point: PMS-22 for the reminder, WOM-30. | Should (Pack-1) | REG [V] 1910.132(d)(1), (d)(2); analysis SAF-07 | Counsel: when a new assessment is needed. Paragraphs (d) and (f) apply only to the sections named in 1910.132(g) (respirators are separate) |

## Grounding

Tag: PARTIAL (G4 summary table). REUSE: the regulated pack record registry (site and location columns, status list with a closing status, addenda only after close, record signature, retention default as data, hold, export), the review task with a due clock on a pack record subject. NET-NEW: an attached document (field kind `document_ref`, Addendum S5a), required-at-certify (S5e), lock on signing (S5f), the reassessment reminder bound to a pack record, the manifest path that ships the record type (S1).

Evidence (G4 and G1; paths relative to the repo root C:\REPOS\Wrenchwell_run12, main 7d977bc7):
- `app.pack_record` carries `site_id`, `location_node_id`, `title`, `fields jsonb`, `record_version` (`backend/src/Wrenchwell.Data/Migrations/Sql/M089_PackRecords.sql:36-55`); the workplace therefore needs no new column.
- Signature and addendum paths exist: `PackRecordService.SignAsync`, `AddAddendumAsync` (`backend/src/Wrenchwell.Modules.Retention/PackRecordService.cs:~225-291`); `record_signature` is immutable and human only (M089, actor_kind CHECK).
- Lock comes only from a closing status, not from a signature (`PackRecordService.cs:126,149`, G4 finding 0.4), so S5f is needed.
- `required` is enforced at create on every merge (`PackRecordSupport.cs:206`), so "required before certified" is S5e (G4 finding 0.3).
- The core reminder register is bound to `app.document`, not to pack records (`M099_PermitsDocumentsHolds.sql:347`, `ControlledDocuments.cs:208`); a `review_task` clock can target a pack record (`M086_ReviewTasks.sql:71`, `ReviewTaskService.cs:223`).
- No attachment on pack records (G4 finding 0.3); no manifest key ships a record type through the product path (G5 finding 2; S1).

SAF findings for this row (G4, SAF-07 section 4, plus this writer):
- SAF-07a: "reassessment date is an admin-set reminder labelled customer policy": retention basis has `company_policy` (`SystemSeeder.Packs.cs:10`) but a reminder label is not a field. Resolved in Design: a rule value with basis `company_policy` and a clock template label.
- SAF-07b: the reminder is cited to PMS-22 but the register that exists reminds on documents, not pack records; resolved by the review task clock (G4 hook).
- SAF-07c (writer): F1 says paragraphs (d) and (f) apply only to the sections named in 1910.132(g). The product never decides applicability (S3); the record type carries the notice wording as data "counsel to confirm" (S4) and no text of the standard.

## Design

Data approach (Addendum S20, S1, S5): the Safety manifest (pack family "PPE and hazard communication", code supplied by the SAF-13 entry; examples below use `safety_ppe`) registers one pack record type through the S1 versioned upsert.

- Record type `ppe_hazard_assessment`: regulated true; status list `draft` (open), `certified` (closing); signature level from PEN-14 (default as built in Run 9: password plus second factor); title default "Certification of hazard assessment" (layout attribute `title_default`, the person may add an area suffix).
- Fields (layout version 1): `assessed_on` date (required at certify), `assessed_through` date (optional, for a multi-day assessment), `workplace_note` text max 200 (optional; the workplace itself is the `site_id` plus `location_node_id` columns, so area scoping and RLS apply), `attached_document` document_ref (optional), `reassess_by` date (computed, read-only, label "Reassessment reminder (customer policy)").
- The person certifying is the signer of the single slot (`signature_slot_rule` slot 1, single, meaning `certified`); the record shows the signer name, time and level from `record_signature`, not a duplicate field.
- Lock on signing (S5f): signing the single slot moves the record to `certified` (closing); `sealed_regulated` is stamped; later changes only by `pack_record_addendum` (PEN-13).
- Reminder (SAF-07a, S20): a rule value `safety.ppe_reassess_months` (number, basis `company_policy`, citation text "customer policy", no shipped value) set by an Administrator through the existing rules admin (`configuration.edit`). When the value is set at certification, a follow-up rule in the layout (`follow_ups`, a generic additive layout key read by the pack follow-up service introduced for SAF-66) creates one review task from template `ppe_reassessment` (subject_kind `pack_record`, clock template non-regulated, label "customer policy", warn lead from the clock template) due at `assessed_through` (or `assessed_on`) plus the months; `reassess_by` is stored for display. When the value is unset, no task is created and the record shows "No reassessment interval set (customer policy)". No number is shipped.
- Retention: record type retention block says source "none stated in the sections read" (SAF-68), so no policy row, no stamp: keep until the licensee sets a period (D10a). Legal hold, export and the audit packet come from the core.
- Endpoints (area `pack_records`, existing): `POST /pack-records` (create, `RequiresOperationId`), `PATCH /pack-records/{id}` (edit), `POST /pack-records/{id}/sign` (sign), `POST /pack-records/{id}/addenda` (edit), `GET /pack-records/{id}/effective` (view). No new route.
- Audit events (all existing, same transaction): `records.packrecord.created`, `records.packrecord.updated`, `records.packsignature.signed`, `records.packrecord.closed`, `records.packaddendum.added`; reminder task creation writes `records.packfollowup.created` (new, SAF-66 owns the constant).
- Screens: none new; the generic Pack record list and detail (lazy `records/pack`) render the form from the layout. Document attachment uses the S5a `document_ref` picker.
- Protected attributes: none. Person only (S27): rules, imports, AI and service accounts never create, edit, sign or close it (SAF-71).
- RS: retention (keep default, source "none stated"), signatures (lock on signing), AI refusal, isolation (pack-switch gate), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the certificate is a claim; a certified record must show the original plus dated addenda, never an overwritten date. The wording on screen is "records", the title is the source's title.
- Imani Broussard [SME]: no generated assessment text; an AI actor is refused at create and sign and the refusal is audited.

## Acceptance

### SAF-07-AC1: A record holds workplace, certifier, dates, title and an attached document

- **Given** organization Alpha with `safety_ppe` switched on from 2027-01-04, user Dana Ortiz (Safety Coordinator template at Plant 1, time zone America/Chicago, with `pack_records.create`, `edit`, `sign`) and an uploaded document "PPE assessment worksheet" revision 1
- **When** Dana creates a `ppe_hazard_assessment` record on 2027-02-01 for location node "Press Hall" with assessed_on 2027-01-25, assessed_through 2027-01-27 and the document attached, then signs slot 1 with meaning `certified` at 09:20 local
- **Then** the record shows status `certified`, title "Certification of hazard assessment", site Plant 1, area Press Hall, both dates, the attached document, one `record_signature` naming Dana at 2027-02-01 09:20 America/Chicago, `sealed_regulated` true, and the audit has `records.packrecord.created`, `records.packsignature.signed` and `records.packrecord.closed`

### SAF-07-AC2: Certified record takes addenda only; required fields checked at certify (negative)

- **Given** the certified record of AC1 and a second draft record with no assessed_on
- **When** Dana sends `PATCH /pack-records/{id}` changing assessed_through on the certified record, then `POST /pack-records/{id}/reopen`, then signs the draft
- **Then** the edit answers 409 `record_sealed` "This record is closed. Add an addendum with a reason instead of editing it."; the reopen answers 409 `record_sealed_regulated` "A regulated record cannot be reopened."; the sign answers 422 `fields_invalid` "assessed_on is required before this record can be certified"; an addendum with reason "Assessment end date corrected" changing assessed_through to 2027-01-28 is accepted and `GET .../effective` shows 2027-01-28 while the stored field still reads 2027-01-27

### SAF-07-AC3: Reassessment reminder is an admin-set customer policy

- **Given** the rule value `safety.ppe_reassess_months` set to 12 by Administrator Alex Chen on 2027-01-04 (basis `company_policy`, citation "customer policy") and a clock template with a 30 day warn lead
- **When** the record of AC1 is signed on 2027-02-01
- **Then** one review task "PPE reassessment" exists for the record due 2028-01-27 labelled "customer policy", the reminder notice goes out on 2027-12-28 (site local), `reassess_by` reads 2028-01-27, and no standard number is stored anywhere in the shipped pack; where the rule value is unset (organization Charlie) no task is created and the record shows "No reassessment interval set (customer policy)"

### SAF-07-AC4: Tenant isolation with negative control

- **Given** the certified record of Alpha, an Administrator of organization Bravo with no `safety_ppe` switched on, and an Alpha user whose sites do not include Plant 1
- **When** each calls `GET /pack-records/{id}` and `POST /pack-records` with type `ppe_hazard_assessment`
- **Then** both get 404 with the same body as an unknown id and see no row or count; negative control NC1 is Dana reading the record (200) and NC2 is Dana creating a record (201), proving the 404 comes from the guard

### SAF-07-AC5: Audit in the same transaction and idempotent create

- **Given** a create request with `X-Client-Operation-Id` 0192f0aa-7007-7000-8000-000000000007, and a second case where the audit writer is forced to fail
- **When** the request is sent twice, and the failing case is run
- **Then** one record and one `records.packrecord.created` row exist (the second call returns the same record, 200); in the failing case no `app.pack_record` row exists

### SAF-07-AC6: Person only and keep by default

- **Given** an AI actor, a rule actor and a service account with `pack_records.sign`, and the certified record of AC1 with no retention period set
- **When** each tries to sign a draft record, and the retention status of the certified record is read
- **Then** each signing attempt answers 403 `human_only` with an audit row carrying the actor kind and no signature row exists; the retention status reads "No period stated by the source; kept until you set one" and no `retain_until` stamp exists

## Out of scope here

Respirator and other PPE sections (F1 section 11); the PPE item register (SAF-63, deferred, Addendum S29).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Certification locks on signing (F501, record_locked); a missing assessed_on or a false must-be-true field is 422 required_fields_missing (F503, F932).
