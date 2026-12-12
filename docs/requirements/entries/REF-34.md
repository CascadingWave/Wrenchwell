---
id: REF-34
title: "Mothball pause and resume of the clocks the source names"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-34 (S84 84.106(d)(3), (i), (l)(10); S84 84.102; PMS-14); grounding G3 (REF-34); Addendum RR12, RR18"
tag: PARTIAL
decisions: ["RR12", "RR18", "RR27", "RR1"]
owner-overlap: "REF-29 (pause fields on templates), REF-48 (R5: the inspection schedule does not pause by default), AST-15 (downtime interval, built), REF-37 (R4: overdue reader), PMS-14 (regulated PMs are not auto-suspended)"
screens: ["Asset status dialog (mothball confirmation)", "Appliance clocks panel (paused clocks and what did not pause)"]
components: ["clock_template_version.pause_event_filter and resume_event_filter", "ClockEventStarter.PauseEventsAsync (payload filter, review-task resolver)", "ClockEventCodes refrigerant_added, appliance_mothballed", "class pack_config status_confirmations", "AssetService.ChangeStatus"]
---

# REF-34 - Mothball pause and resume

## Requirement

Marking an appliance (or an isolated component) as mothballed, with the date and a confirmation that refrigerant was evacuated to at least atmospheric pressure, **pauses the clocks the source names**: appliance repair, verification and extension, and retrofit or retirement and extension. The clocks **resume on the day additional refrigerant is added** to the appliance or the isolated component. Days used before the pause are kept; the remaining days resume. Both dates are recorded. **The leak inspection schedule is not in the list and does not pause by default.** This is the only automatic suspension a regulated clock accepts; the general PMS-14 exemption stays.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(d)(3), (i), (l)(10); S84 84.102; PMS-14; SME:CL, WF

Open question (F5 file): Does the resume day count? Does inspection pause? (Q2, Q8). Pause is not in PMS-21 (CG2)

## Grounding

Tag: PARTIAL. CG2 is stale: pause and resume are built (Run 9 PEN-04) and only templates that opt in pause.

- `ClockInstantMath.ShiftDays` (`ClockRun9Contracts.cs:108`): resume date plus days left, never past an unshifted cap; `DeadlineClocks.PauseAsync/ResumeAsync` (`Work/DeadlineClocksRun9.cs:181-206`), event paths `PauseFromEventAsync :208`, `ResumeCoreAsync :247-300`; `work_order_clock_pause` keeps both dates and `days_shifted`; template fields `pause_allowed`, `pause_event_code`, `resume_event_code`, `pause_extends_cap` (`ClockTemplateService.cs:257,295-300`). The resume day is day 0 of the remaining days (a convention fixed in code, not data, Q8).
- Mothballed is an asset status with `mothball_interval_days` and `asset.status_changed` (`M099:525-538`, `AssetService.Status.cs:151-153`); the appliance asset id is the EntityId.
- F5-REF-34-1 (real gap): pause and resume match only the audit action (`PauseRule`, `PauseEventsAsync`, `ClockEventStarter.cs:~315-345`), so `asset_status_changed` would pause on ANY status change; and the match is `c.SubjectId == row.EntityId`, so a review-task clock never matches an asset event (G3 section 1 item 1).
- F5-REF-34-2: there is no allow-listed code for a refrigerant addition; the stock audit EntityId is not the appliance.
- F5-REF-34-3: the evacuation confirmation has no field on the status change (reason and `effective_at` only), and the core requires a mothball interval value.

## Design

- Additive `pause_event_filter` and `resume_event_filter` (jsonb, dotted-path equality, as `start_event_filter`), M241. `ref84.repair` pause: code `appliance_mothballed` (action `asset.status_changed`) with filter `{"new.status": "mothballed"}`; resume: code `refrigerant_added` (action `refrigerant.transaction.posted`) with filter `{transaction_type: "addition"}` and `appliance_id` in the payload.
- Resolver fix: for a review-task clock the match key is the task's subject exceedance record's `asset_id` (the appliance); the same fix serves `ref84.followup` and the hook-started templates with `pause_allowed`.
- Content: templates that pause are the ones the source names (spec 2.2); the leak inspection schedule is a PM, not a clock, and keeps running (RR18); the clocks panel states which clocks paused and which did not.
- Mothball action: class `pack_config.status_confirmations` requires `evacuated_atmospheric` on the status change (422 `status_confirmation_required`), stored in the event payload with `effective_at`; `mothball_interval_days` default from `pack_config`. The mothball status change keeps `assets.edit` plus the class action verb `refrigerant.edit` (RR27). An isolated component is its own appliance record (one circuit per record, RR1), so the same path applies.
- Pause history: the existing pause rows show both dates and days used; surfaced on the clocks panel.
- Audit: `workorders.clock.paused|resumed` (payload gains the matched event code), `asset.status_changed` (gains `confirmations`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Facility manager lens [SME]: a mothballed walk-in looks stopped; the screen must say which clocks paused and that the quarterly inspection continues [INF].
- Colette (counsel lens) [SME]: whether the resume day counts and whether inspection pauses are open; both must be changeable as data or a flagged convention [INF, U].

## Acceptance

### REF-34-AC1: pause and resume keep the remaining days (source acceptance)
- **Given** a `ref84.repair` clock started 14 May 2027 with due 13 Jun 2027 and 12 days left on 1 Jun 2027
- **When** Hannah Pruitt mothballs the appliance on 1 Jun 2027 with the evacuation confirmation, and Luis Ortega posts a refrigerant addition to it on 1 Sep 2027
- **Then** the clock pauses on 1 Jun and resumes on 1 Sep; it shows 12 days left from 1 Sep, due 13 Sep 2027; the pause history lists 1 Jun and 1 Sep and the days kept

### REF-34-AC2: only mothballing pauses (source acceptance of the filter)
- **Given** a running `ref84.repair` clock
- **When** the appliance status changes to out of service, then to standby, then to mothballed
- **Then** the first two changes pause nothing (no `workorders.clock.paused` row); the third pauses the clock

### REF-34-AC3: the confirmation is required
- **Given** an appliance of the class with `status_confirmations` for mothballed
- **When** Hannah submits the status change to mothballed without `confirmations`, and then with `evacuated_atmospheric`
- **Then** the first is 422 `status_confirmation_required` and nothing changes; the second succeeds, stores the confirmation and the effective date in the status event, and pauses the named clocks

### REF-34-AC4: the leak inspection schedule is not paused
- **Given** an appliance with a running repair clock and a regulated leak inspection PM instance
- **When** the appliance is mothballed
- **Then** the repair clock pauses, the PM instance keeps its due date and keeps counting, and the clocks panel lists "leak inspection schedule: not paused" (counsel to confirm)

### REF-34-AC5: an addition to another appliance does not resume
- **Given** two mothballed appliances with paused clocks
- **When** an addition is posted to the first
- **Then** only the first appliance's clock resumes; the second stays paused

### REF-34-AC6: permission and cross-organization (negative)
- **Given** a user without `assets.edit`, a technician without the class verb, a rule, and a Bravo administrator
- **When** each tries to mothball an Alpha appliance
- **Then** the first two get 403, the rule is refused as a non-person for the regulated clock effect (no pause), Bravo gets 404; a user with `assets.edit` and the verb succeeds (NC1, NC2)

### REF-34-AC7: replay and concurrency
- **Given** the mothball request sent twice with the same operation id, and a mothball and an addition arriving in the same second
- **When** processed
- **Then** one status event and one pause row exist for the replay; the concurrent pair resolves by occurred-at order (addition before the mothball date does not resume anything), and a resume with no open pause is a no-op with no error

## Deferred

The inspection schedule's own behaviour while mothballed is REF-48 (R5, RR18: keeps running). The overdue reader and repeating overdue notice for review-task clocks are REF-37 (R4). The pause of the capped extension clock (`pause_extends_cap`) follows content and counsel (OQ4).
