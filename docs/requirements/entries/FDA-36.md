---
id: FDA-36
title: "Records review task (7 working days)"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-36 (REG 117.165(a)(4)(i), (ii), 117.155(a), 117.145(c)(1), 117.150(d); D5, D6, PMS-21; SME:WF, MD; core gaps CG4, CG8); grounding G5 (FDA-36); Addendum PD27"
tag: PARTIAL
decisions: ["PD27", "PD1", "PD28", "D5", "D6", "RD5", "PEN-01", "PEN-10"]
owner-overlap: "FDA-39 and FDA-40 (records reviewed), FDA-26 (R6, calibration record reviewed), FDA-41 (finding offers a draft), FDA-49 (R8, 2-year figure as data), FDA-47 (R8, signature level)"
screens: ["reviews/tasks (queue)", "food/reviews/:taskId (record the review)", "pack-records/:id (review record)"]
components: ["review templates food.review_*", "clock food.review_7wd", "record type fda_record_review", "FoodReviewCompletion (IPackRecordLifecycle.SlotSignedAsync)", "ReviewTaskService.CompleteFromRecordAsync", "template flag complete_by_record", "subject kind calibration_record", "event code calibration_approved"]
---

# FDA-36 - Records review task (7 working days)

## Requirement

**Records review task.** Records of monitoring and of corrective actions are reviewed within 7 working days after the records are created (a longer time needs a written justification from the qualified individual); records of calibration and other verification are reviewed within a reasonable time. The pack generates a review task per record or per batch, with a clock whose number comes from pack data and is labelled with its source, to a reviewer role queue (never auto-assigned, D5). The reviewer signs "reviewed" or records a finding; an extension needs a written justification. The reviewer field records "reviewed by, or under the oversight of, [named qualified person]". A reviewer without a matching qualification shows a warning (D6), no block. Acceptance (F2): a record created on a Monday creates a review task whose due date counts working days at the site (PLN-09); an overdue task escalates; the justification is stored. Applies to records held in Wrenchwell only. Priority: Should (Pack-1). Source: 21 CFR 117.165(a)(4)(i), (ii); D5; D6; PMS-21; SME:WF, MD.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Working-day clock, site calendar and pack clock item are built (per grounding, not re-read: `ClockContracts.cs:13,21`, `Tenancy/SiteCalendarService.cs:14-29`). A pack review template ties to one record type with `create_on_event_code pack_record_created` (`Packs.Content/safety/safety_equipment.pack.json:601-620`).
- Generic completion refuses non-persons and requires a holder (`Work/ReviewTaskService.cs:376-385`) but would complete a pack template by hand since pack templates are `SignatureRequired false` (`Work/PackClockReviewTemplates.cs:699`). `CompleteFromRecordAsync` completes by a record and satisfies the clock (`ReviewTaskService.cs:416-435`).
- `review_tasks.complete_on_sign` completes tasks whose subject is the signed record itself (`Retention/FleetR4RecordRules.cs:200-223`), which does not fit here: the subject is the reviewed record.
- Subject kinds are a closed list; the core calibration record is not one (`Work.Contracts/ReviewContracts.cs:7-17`, `M086_ReviewTasks.sql:37-38,71`).

## Design

- Record type `fda_record_review` (regulated, simple, `reviewed` closing status by signature): fields reviewed record (kind and id, write-once), result `reviewed` or `finding`, reviewed by (the caller), under oversight of (optional, qualification warn), finding text (required for a finding), justification (optional).
- Templates `food.review_corrective_action`, `food.review_correction` and one per R6 sanitation or monitoring type, event `pack_record_created`; `food.review_calibration` on new subject kind `calibration_record` and event `calibration_approved`. Clock `food.review_7wd`: 7 working days as data labelled unverified with a citation property only (PD27). Calibration "a reasonable time" ships a placeholder clock flagged for Owner (spec RC5).
- New template flag `complete_by_record`: the generic complete route refuses 409 `review_completed_by_record`. `POST /food/review-tasks/{taskId}/record` (role holder, person only) creates the draft with `source_ref review_task:<id>`; the signature of slot 1 completes the task through `FoodReviewCompletion`. A finding offers a draft correction or corrective action (FDA-41).
- Qualification requirement `food_qualified_individual` on the record type, enforcement warn; the sign response carries the warning and the sign goes on.
- Extension and escalation use the existing routes; the justification is stored on the extension row.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Planner lens (Marcus Delacroix persona): plants run Saturday shifts and holiday weeks, so the due date must follow the site calendar, not Monday to Friday [SME]. Quality lens (Walter Fontaine persona): the 7-day figure is read from one source and unverified, so it is data the customer can change and counsel confirms (Q14) [SME].

## Acceptance

### FDA-36-AC1: due date counts working days at the site, task escalates
- **Given** Alpha Foods, site Plant 1 working Monday to Saturday with 2027-07-05 closed, a corrective action created with `found_at` Monday 2027-06-28 08:00, and the food record reviewer role queue held by Priya Nair
- **When** the event creator runs
- **Then** one open task of `food.review_corrective_action` exists on the record in the role queue, unassigned, due Wednesday 2027-07-07 (7 working days, start day not counted, Sunday and the closed Monday skipped); after the due instant passes the task escalates through the clock, and a justified extension of 10 or more characters is stored on the extension row

### FDA-36-AC2: only the signed review record completes the task (negative)
- **Given** the open task and Priya
- **When** Priya calls the generic task complete with outcome "looks fine", then records the review through `POST /food/review-tasks/{id}/record` and signs slot 1 with result `reviewed`
- **Then** the generic complete is refused 409 `review_completed_by_record` and the task stays open; the signed record completes the task once with outcome "reviewed", the clock is satisfied, `food.review.completed` is audited; an AI, rule, import or service-account caller of either route is refused with one audit row; a reviewer without the qualified-individual qualification sees the warning and is not blocked

### FDA-36-AC3: calibration review, finding offer, replay and isolation
- **Given** a calibration record approved by Lena Ruiz, a review task created for it, Bravo's administrator Nadia Cole, and Priya recording the review with result `finding` and finding text
- **When** Priya sends the record call five times (two at once) and signs; Nadia opens the task and the calibration record by id
- **Then** one review task exists for the approval and one review record exists (`source_ref review_task:<id>`); the finding shows a button offering a correction or corrective action and creates nothing until pressed; Nadia gets the same 404 body for both and nothing changes

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA36_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
