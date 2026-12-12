---
id: FLT-35
title: "Periodic inspection as a regulated PM per vehicle, advanced by the inspector's signed report"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-35 (F4-E); F4 open question 6; grounding G3 (FLT-35, headline 6 and 7)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL15", "Run 13 Addendum FL1", "Run 13 Addendum FL28", "Run 13 Addendum FL16", "PD23", "PD1", "PMS-12"]
owner-overlap: "PMS-01, PMS-02, PMS-03, PMS-12, PMS-22, PLN-02, PLN-08 (PM engine), FLT-14 (each unit is its own vehicle), FLT-36 to FLT-39 and FLT-42 (report, validity, return gate), FLT-52 (R4 board)"
screens: ["PM detail and schedule board (existing)"]
components: []
---

# FLT-35 - Periodic inspection as a regulated PM, per vehicle

## Requirement

**Periodic inspection as a regulated PM, per vehicle.** Each fleet-class vehicle, including each unit of a combination (FLT-14), gets a regulated PM: fixed schedule, hard maximum "per source 396.17(c): passed an inspection at least once during the preceding 12 months", measured with PD23 arithmetic (12 calendar months; last day of a short month; site-local). Early warning and escalation use the expiry service (PMS-22); calendar exclusions and board moves never move the maximum (PLN-08, PLN-02). Early completion: the next due stays on the fixed schedule unless the pack data says otherwise (PMS-12). Extension point: PMS-01, PMS-02, PMS-03, PMS-12, PMS-22. **Acceptance:** Given a vehicle whose last passing inspection was 11 months and 20 days ago, when the early-warning lead time has passed, then the vehicle shows as due and appears on the compliance board; given a drag on the schedule board past the maximum, then it warns or blocks as the PM is set (PLN-02).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.17(a), (c); CORE PMS-02, PMS-03, PMS-12, PMS-22, PLN-02, PLN-08, PD23; SME:TB, MD

Open question (F4 file): Is "preceding 12 months" counted to the day or to the end of the month for an own-shop inspection? (counsel)

## Grounding

Tag: PARTIAL, mostly REUSE. REUSE: the regulated PM, month arithmetic, board guards, reminders, class targets. NET-NEW: pm_definitions keys, PM completion by a signed pack record, and the rule that the pack path wins over the core tracker seal.

- Regulated PM of kind `inspection_periodic`, fixed schedule; 12-month hard maximum via `SiteDateMath.AddMonths` (month-end clamp, PD23: `Tenancy.Contracts/SiteDateMath.cs:93-103`; `PmCalendar.Add :236-243`); `LatestAllowed` counts from last completion else activation (`PmCalendar.cs:68-73`); site-local dates (`PmCompletion.cs:28`).
- Calendar exclusions never move it; board drag past it warns or blocks per `hard_max_action` (`PmGenerator.cs:514-521`, `PlanningService.cs:116-130`); early rules `from_previous_due` or `reset_from_completion` (`PmContracts.cs:71-75`; applied at `PmProgress.cs:44`); reminders `ReminderService.cs`.
- A regulated or tiered PM cycle also creates a tracker instance per vehicle (`PmGenerator.cs:462-466`) visible in the inspection list and RPT-15 `cmp_inspections` with `hard_max_local_date` and `valid_through_local_date` (`ComplianceReports.cs:130-150`).
- `pm_definitions` provisioning passes `Regulatory`, `Authority`, `RequirementText`, `CertificateRequired`, `EarlyCompletionRule` as null (`PackPmDefinitions.cs:~105-112`; record `PmScheduleInput` `PmContracts.cs:284-294`), so a pack PM produces a hard maximum but no tracker instance unless a tier exists.
- The core tracker pass is recorded by `RecordResultAsync :229` and sealed by a different `scheduling.approve` holder in `SealAsync :376`; only the seal advances the PM (`PmCompletion.CompleteCycleAsync`).

F4- findings:
- F4-FLT-35a: F4 "PMS-02 fixed schedule only" is a rule default `regulated_floating_allowed=false` (`system-seed.json:540-548`), not a constraint (same finding as Safety G4).
- F4-FLT-35b: F4 "expiry service (PMS-22)": reminders are `ReminderService`; the "expiry" of a tracker certificate is a separate concept.
- F4-FLT-35c: hard maximum counts from the switch-on date unless a last completion exists; each vehicle's last passing inspection must be seeded (see Design, no import because imports cannot act on regulated records).
- F4-FLT-35d: the 396.17 "preceding 12 months" counts to the day in the engine; the state-program derivation counts to the month end (FLT-41). Both are data choices; counsel question 6 stays open.

## Design

- Pack data: a `pm_definitions` item for class `vehicle` (each unit of a combination is its own asset, so a class target covers every unit): kind `inspection_periodic`, `regulatory: true`, `authority` (data), citation `396.17(c)` (marked `unverified`), fixed schedule, interval 12 months, hard maximum 12 `months`, `hard_max_action` `block` (working default; `warn` is a per-PM setting), `certificate_required: false` (the signed report is the certification), `early_completion_rule` `from_previous_due` (default, PMS-12), `completion_sources: [{record_type: periodic_inspection_report, performed_field: inspection_date, guard: all_components_pass}]`. No requirement text is shipped (pack rule). The checklist template is empty (`empty_allowed`, FL14).
- Additive code (new migration for `app.pm_schedule.completion_sources jsonb null`, number assigned at build, shared with FLT-20): the `pm_definitions` handler passes `regulatory`, `authority`, `certificate_required`, `early_completion_rule` and `completion_sources`; `pack_record.signed` is added to the PM and clock event-code allow-lists (`PmEventCodes` and `ClockEventCodes`, structural test PEN07). On that event the PM engine completes the cycle for the record's asset when the PM names the record's type in `completion_sources` and the guard holds (every component of the latest linked set passes, the same reader as FLT-39); performed date = the named field's date, site-local, or, for a follow-up that completes a set, the earliest passing component date (FLT-39). Completion is keyed by (PM instance, record id) so a replayed event completes once.
- Pack path wins (Addendum FL15): for a PM with `completion_sources`, `InspectionService.SealAsync` of its tracker instance does not advance the PM and is refused 409 `pm_completion_by_record`; the tracker instance mirrors the PM state. A one-person fleet therefore completes the annual inspection with the inspector's signature alone.
- Seeding a vehicle's last passing inspection: the person records it as a `periodic_inspection_report` with a past `inspection_date` (own or outside, FLT-40) and signs; the same path completes the PM from that date. Without one the maximum counts from activation.
- Endpoints (existing): PM and instance reads (`scheduling.view`), board move (`scheduling.edit`, PLN-02), `POST /pack-records/{id}/sign` (`pack_records.sign`). Reminders: existing PMS-22 job. No new route, no new Worker job.
- Audit (same transaction): new `scheduling.pm.completed_by_record` (PM, instance, record id, performed date, source type); reused PM events and `records.packsignature.signed`. Retention: no new record type. RS (signatures, retention): the PM maximum, its citation and its completion sources are protected pack data (FLT-56).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Marcus Delacroix [SME]: forty trucks first entered in one month will all fall due together; that is FLT-43 (deferred), and the engine must at least never let a board drag move the maximum [INF].
- Terrence Boudreaux [SME]: the annual inspection must come due with the date the inspector signed, not the date someone else clicked a seal.

## Acceptance

### FLT-35-AC1: due soon after the lead time (source acceptance)
- **Given** vehicle TRK-101 whose last passing inspection was signed with `inspection_date` 2027-01-10 (hard maximum 2028-01-10), reminder lead 30 days, site America/Chicago
- **When** the PMS-22 job runs on 2027-12-30 (11 months and 20 days later)
- **Then** the PM instance reads due soon, the early-warning notice was sent from 2027-12-11, the tracker instance shows `hard_max_local_date` 2028-01-10, and the FLT-52 board (R4) reads it

### FLT-35-AC2: board drag past the maximum warns or blocks as the PM is set
- **Given** the PM with `hard_max_action` `block` and a second vehicle TRK-102 whose PM is set to `warn`, both with maximum 2028-01-10
- **When** a planner drags each next inspection to 2028-01-12 on the schedule board
- **Then** TRK-101's drag is refused by the existing hard-maximum refusal; TRK-102's drag is allowed with the existing warning; a shutdown week in the calendar did not move either maximum

### FLT-35-AC3: PD23 arithmetic and site-local dates
- **Given** a signed report with `inspection_date` 2028-02-29, and another signed at 23:30 America/Chicago on 2027-03-01 (stored 2027-03-02 05:30 UTC)
- **When** the PM completes for each
- **Then** the first maximum is 2029-02-28 (last day of the short month) and the second is 2028-03-01 (the site-local date, not the UTC date)

### FLT-35-AC4: the inspector's signature advances the PM; the seal does not (collision rule)
- **Given** TRK-101's PM with `completion_sources`, an all-pass report, and a different user holding `scheduling.approve`
- **When** the inspector signs, and then the other user tries to seal the tracker instance
- **Then** the PM completed on the signature with one `scheduling.pm.completed_by_record` row, the seal is refused 409 `pm_completion_by_record`, and a report with a failed component signs and locks but does not complete the PM

### FLT-35-AC5: replay and concurrency are idempotent
- **Given** the signed report of AC4 and a retried `pack_record.signed` job
- **When** the event is processed twice, and two planners open the PM at the same time
- **Then** the cycle completes once (keyed by instance and record id), the second processing writes no audit row, and a stale row version on a PM edit answers the existing 409

### FLT-35-AC6: isolation with negative control
- **Given** Alpha's PM instances and an administrator of organization Bravo, and an Alpha user outside Depot North
- **When** each reads the instance of TRK-101 and moves it on the board
- **Then** both get 404 with the same body as an unknown id; negative control NC1 (Alpha planner reads) and NC2 (Alpha planner moves within the maximum, 200)

## Deferred

None. Spreading first due dates over the year (FLT-43) is a Could deferred by Addendum FL29.
