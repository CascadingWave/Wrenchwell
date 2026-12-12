---
id: FDA-41
title: "Created from a failed step or finding, only after user confirmation"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-41 (WOM-14; D5; SME:RT); grounding G5 (FDA-41); Addendum PD28"
tag: NET-NEW
decisions: ["PD28", "PD21", "PD10", "PD1", "D5", "D4"]
owner-overlap: "FDA-39 and FDA-40 (record types), FDA-28 (R6, out-of-tolerance source), FDA-14 (R6, skipped release step), FDA-11 (R5, broken-part flag), FDA-36 (finding source), FDA-56 (R8, automation limits)"
screens: ["work-orders/:id (step offers)", "inventory/calibrations/:id (offer)", "pack-records/:id (Records opened from this)"]
components: ["POST /pack-records/draft-from", "GET /pack-records/by-source", "step view Offers (pack_step_code read)", "layout key draft_offers", "IKeyedPackRecords"]
---

# FDA-41 - Created from a failed step or finding, only after user confirmation

## Requirement

**Created from a failed step or finding.** A failed or flagged step, an out-of-tolerance calibration (FDA-28), a broken-part flag (FDA-11) or a skipped release step (FDA-14) offers a draft correction or corrective action linked to the source. The draft exists only after the user confirms. Acceptance (F2): no draft is created silently; the link shows both ways. Priority: Should (Pack-1). Source: WOM-14; D5; SME:RT.

## Grounding

Tag: NET-NEW (small, code). Re-verified on main 6bc2978c.

- A step failure today notifies, follows up or sets out of service, and never creates a pack record (`Work/WorkOrderStepService.cs:198-208`; `Work.Contracts/ChecklistContracts.cs:61-69`).
- Idempotent keyed create (`Retention/KeyedPackRecords.cs:29-51`, `M236_PackRecordSourceRef.sql`). Pack step flags are read through `pack_step_code` (`WorkOrderStepService.cs:786-804`, `M128_PackStepCodes.sql`). Healthcare shows a non-blocking prompt pattern (`Data/ShutdownPromptReads.cs:9-67`).
- Links are rows of `pack_record_link` read by target through `ix_pack_record_link_target` (`M113_PackRecordLinksEntries.sql:51`); link kinds are widened by M320.

## Design

- Pack step key `on_fail_record_types` (max 3, validated at load) read through `pack_step_code`; the step view gains read-only `Offers`.
- `POST /pack-records/draft-from` (person only, `pack_records.create` at the source's site, operation id): body `sourceKind` (`step`, `calibration`, `pack_record`), `sourceId`, `recordTypeCode`. Validates the source really offers the type (a failed or skipped step listing the type; an APPROVED `fail` or `adjusted` calibration record; a pack record whose layout lists the type in `draft_offers`), else 422 `draft_not_offered`. Pack on at the site, else 409 `pack_not_active`.
- Creates through `GetOrCreateAsync`, `source_ref draft:<kind>:<id>:<type>`, status `draft`, source fields written, both links added, `food.action.draft_created` audited. Nothing else creates a draft: the failing event alone creates zero records. No AI, rule, import, sync or service-account route.
- `GET /pack-records/by-source?kind=&id=` lists records opened from a source; step, calibration and record views show "Records opened from this".

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Floor lens (Rosalie Thibodeaux persona): the offer is a button on the failed step, two taps to either record, and dismissing it costs nothing [SME]. Planner lens (Marcus Delacroix persona): a silent draft would clutter the queue and read as an admission, so nothing is created until a person presses [SME].

## Acceptance

### FDA-41-AC1: offer on a failed step, draft only after confirmation
- **Given** Alpha Foods, site Plant 1, a pack checklist step "Metal detector test piece detected" whose pack step lists `fda_corrective_action` and `fda_correction`, and Tom Becker on the order
- **When** Tom records the step failed, then later presses "Open a corrective action" and confirms
- **Then** after the failure alone zero pack records exist and the step view shows two offers; after the confirm exactly one draft corrective action exists, `trigger_kind failed_step`, linked to the step, and the step view lists it under "Records opened from this"

### FDA-41-AC2: replay, wrong source and non-person (negative)
- **Given** the failed step, a passed step, and a service account, a rule and an AI assistant
- **When** Tom sends the confirm five times (two at once), then asks for a draft from the passed step, and each non-person calls `draft-from`
- **Then** one record exists in total from the first; the passed step answers 422 `draft_not_offered`; the three non-person callers are refused 403 with one `records.regulatedaction.refused` row each and `food.action.draft_refused` where the route refused first, creating nothing

### FDA-41-AC3: source kinds and isolation
- **Given** an approved out-of-tolerance calibration CAL-0042, an approved passing record CAL-0043, Bravo's failed step id and Nadia Cole of Bravo
- **When** Priya Nair drafts a correction from CAL-0042 and from CAL-0043, Tom drafts from Bravo's step id, and Nadia reads Alpha's draft
- **Then** CAL-0042 creates one linked draft; CAL-0043 answers 422 `draft_not_offered`; Bravo's step id answers 404 with the unknown-id body; Nadia's read is 404; `by-source` for CAL-0042 shows the draft, and for Bravo's id shows nothing to Alpha

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA41_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
