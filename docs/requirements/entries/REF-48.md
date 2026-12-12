---
id: REF-48
title: "Inspection schedule after an exceedance: starts at the follow-up test date, released by a signed record"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-48 (S84 84.106(g)(1); S82 82.157(g)(1); PMS-01; PMS-02; PLN-08; PD1; SME:CL); grounding G4 (REF-48)"
tag: PARTIAL
decisions: ["RR18", "RR12", "RR13", "RR7", "RF11", "Run 13 FL15"]
owner-overlap: "REF-44 follow-up test entry (R4, anchor), REF-20/23 calculation series (R2, R3), REF-49 leak inspection (completes the PM), REF-34 mothball (R3, does NOT pause this schedule), REF-58 retire (ends the instance), REF-73 permissions (R7)"
screens: ["Inspection schedule panel (refrigerant/appliances/:id/inspections)", "Start schedule form", "Release form"]
components: ["inspection_schedule_start and inspection_schedule_release record types", "PackRecordEffects (set_flag, clear_flag)", "SignPreconditions (linked_entry_held, calc_clear_window)", "pm_definitions ref_inspection_quarterly and ref_inspection_annual", "GET /assets/{id}/inspection-schedule"]
---

# REF-48 - Inspection schedule after an exceedance: starts at the follow-up test date, released by a signed record

## Requirement

**Inspection schedule after an exceedance.** A leak inspection schedule starts at the successful follow-up verification test for an appliance that exceeded its rate. Intervals come from content: commercial refrigeration and industrial process refrigeration of 500 lb or more every three months; 15 lb to under 500 lb once a year; comfort cooling and other once a year; the 82.157 set differs (anniversary or calendar year is a content parameter). Each schedule is a regulated PM with a hard maximum and a source citation. The next inspection is due three or twelve calendar months after the previous inspection (an early inspection moves the next one earlier; the gap never exceeds the interval) [U]. The schedule ends only when a person records a release: no exceedance in the calculation results for four quarters in a row (3-month band) or one year (other bands). The release is human, audited, with the supporting results, and never automatic.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(g)(1) [V]; S82 82.157(g)(1) [V]; PMS-01; PMS-02; PLN-08; PD1; RF11; SME:CL

Open question (F5 file): Anniversary or calendar year; early completion; how to "demonstrate" with no additions (Q8, Q15)

## Grounding

Tag: PARTIAL. The regulated PM engine is built; the start and the release are new generic glue. Run 14 rulings: RR18 (activate at the follow-up test date, not at generation; release is a signed person-only record that reads the calculation history and refuses before four quarters or one year; the PM keeps running while the asset is mothballed, a ruling for Owner), RR12, RR13.

- Regulated PM with hard maximum: `PmScheduleSupport.cs:90-101` (needs `hardMaxValue`, `sourceCitation`, `intervalEffectiveDate`; never consolidated, never floating `:149-151`); activation by a different person with `scheduling.approve` (`:182-189`); the latest allowed date is last completion plus the hard maximum, so an early inspection moves the next due earlier (`Scheduling/PmProgress.cs:40-54`, `PmCalendar.LatestAllowed`); F5 default RF11 is the `reset_from_completion` rule (`Scheduling.Contracts/PmContracts.cs:74-78`).
- Pack data creates the PM: `PackPmDefinitions.cs:21-140` items `regulated`, `hard_max_*`, `interval_*`, `early_completion_rule`, `target_flag`, `completion_sources`, `regulatory`, `citation`; flag-targeted instances by `PmShared.SyncInstancesAsync` (`PmShared.cs:101-137`); completion by a signed record (`PmRecordCompletion.cs:15-27`, Run 13 FL15).
- Regulated PMs keep running while the asset is out of service or idle (`PmGenerator.cs:196`, PD1); mothballed is an asset status (`AssetContracts.cs:9`).
- Flag set and clear are person-only (`AssetService.cs:431-495`, `GuardFlagAsync`).

F5- findings (G4):
- F5-REF-48-1: CG3 and CG4 (computed start events) and CG5 (calculation extension point) are STALE: built in Run 9; only the leak-rate arithmetic is new (R2).
- F5-REF-48-2 (gap): a flag-targeted instance activates TODAY (`PmShared.cs:113`), not on the follow-up test date; a late-entered test would start the hard maximum from the wrong day. Needs an additive activation date argument.
- F5-REF-48-3: the interval and hard maximum are per PM definition, so the band is chosen by definition: one definition and one flag per band (`ref_inspect_quarterly`, `ref_inspect_annual`); the person picks at the setting step.
- F5-REF-48-4 (gap): "released only by a human, refused before four quarters" has no hook; the flag clear route has no reason or record; retiring the PM is the wrong tool.
- F5-REF-48-5: `PackRecordSigned` maps to `records.packsignature.signed` which fires on every slot; use `completion_sources` (fires on the lock) for completion.
- This row deviates from G4 only in naming: the two new layout rule kinds are folded into one `sign_preconditions` list (kinds `linked_entry_held`, `calc_clear_window`) and one effects family (`on_lock`) so REF-51, 53, 58 reuse them.

## Design

- Content (version 1.0.5): two `pm_definitions` `ref_inspection_quarterly` (hard max 3 months, interval 3 months) and `ref_inspection_annual` (12 months), regulated, `early_completion_rule reset_from_completion`, `target_flag`, `regulatory true`, `completion_sources [{leak_inspection, inspection_date}]`, citation, `counting_status unverified`; two protected `flag_definitions`; ruleSets `refrigerant.rule.84_106.inspection_bands` and `...82_157.inspection_bands` (category, min_lb, max_lb, band, interval_months, basis) and `...release_window` (quarterly 4 periods of 3 months; annual 1 period of 12 months); record types `inspection_schedule_start` and `inspection_schedule_release` with layouts of spec 2.4.
- Start: a person with `refrigerant.approve` (coordinator) creates the start record naming the exceedance and the held follow-up test entry (R4 entry kind `followup_test`, status `held`); `follow_up_test_date` is copied from the entry and is the occurrence field (late-entry flag and reason as Run 13); band is suggested from the content table using category and the effective-dated full charge as of that date ("unknown" gives no suggestion, never a zero); a different band needs a reason. Signing runs `linked_entry_held`, then `on_lock set_flag` with the date field: the flag is set, the PM instance activates AT the follow-up test date (additive activation date argument to `SyncInstancesAsync`, default today for every other caller).
- Restart: a start for a LATER exceedance whose follow-up pass is later than the active start ends the active instance (history kept, reason `restarted`) and activates a new one; the same exceedance again is 409 `schedule_already_active`.
- Inspections: a signed `leak_inspection` (REF-49) completes the instance as of its `inspection_date`; next due = date plus interval with the site-local month-end clamp.
- Release: record `inspection_schedule_release` with frozen JSON `evidence` (window, periods, per-period result counts and states, run ids and hashes read from the site's method series, non-shadow, newest non-superseded run per occurred-at), `attestation` (`must_be_true`), reason 10 to 500, `requires_verb refrigerant.release_schedule`. `calc_clear_window` refuses with `release_window_not_met` (before `AddMonths(start, n*m)`), `release_has_exceedance` (an `exceeds` result or an open exceedance record dated in the window), `release_results_unknown` (an `unknown` or `needs_review` result in the window). On lock `clear_flag` ends the instance, history kept.
- Mothball: no pause (RR18); the panel and the notice say "the inspection schedule continues while the appliance is mothballed".
- Read: `GET /assets/{id}/inspection-schedule` gives the state for the panel and the release blockers before the click.
- Audit: `records.inspectionschedule.started`, `records.inspectionschedule.released`, `records.packeffect.applied` (new); `scheduling.pminstance.flag_target_applied` payload gains `activated_on` and the record id; `scheduling.pmcycle.completed_by_record`; refusals `records.signature.refused`. Replay safety: write-once `source_ref` `inspection_start:<follow_up_entry id>` and `inspection_release:<instance id>`.
- Permissions: `refrigerant.approve` (start), `refrigerant.release_schedule` (release; the verb R7 names for this row, added additively by R5), `refrigerant.view` (read); the rule, AI, import, sync and API-key sources are refused (`RegulatedActorGate`).
- Retention: the two record types follow the R6 defaults (REF-64).
- Migrations: none for this row.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a walk-in mothballed for the winter still owes its quarterly inspection under the reading we ship; the screen must say that plainly or the facility manager will think everything stopped [INF, U].
- Walter Fontaine [SME]: the start date is the legal anchor; a record that says "starts today" when the test was in January will be read as backdating. Store the test date, flag late entry, and show both [INF].
- Anil Raman [SME]: use the test's occurred-at, not the job date; recompute in occurred-at order keeps the window honest [INF].

## Acceptance

### REF-48-AC1: annual band, first due and early completion (source acceptance)
- **Given** organization Alpha, site Cold Store 2, appliance RC-118 (category other, full charge 80 lb effective 2025-03-01, rule set 84.106 set), an exceedance record whose follow-up verification test passed on 2027-01-10, and Marcus Bell with `refrigerant.approve`
- **When** Marcus signs an `inspection_schedule_start` with band annual on 2027-01-12, and Tanya Okafor later signs a `leak_inspection` for RC-118 with `inspection_date` 2027-12-15
- **Then** the instance activates with date 2027-01-10 and its first due is 2028-01-10; after the inspection the next due is 2028-12-15 (not 2029-01-10); `records.inspectionschedule.started` and `scheduling.pmcycle.completed_by_record` are written in the signing transactions

### REF-48-AC2: late start does not start the clock late
- **Given** the same follow-up test dated 2027-01-10 and Marcus signing the start on 2027-02-20
- **When** the start is signed with a late-entry reason
- **Then** `late_entry` is true on the record, the instance `activated_on` is 2027-01-10, first due is still 2028-01-10 (not 2028-02-20), and for a test dated 2026-01-10 signed on 2027-02-20 the first due 2027-01-10 shows overdue at once

### REF-48-AC3: release before the window is refused (source acceptance)
- **Given** quarterly band appliance RC-204 (commercial refrigeration, 620 lb) started with follow-up test 2027-01-10, no `exceeds` result since, and Marcus holding `refrigerant.release_schedule`
- **When** Marcus signs a release on 2027-09-30
- **Then** the response is 422 `release_window_not_met` naming 2028-01-10 as the window end, the flag and the instance are unchanged, and one `records.signature.refused` row exists; the same release on 2028-01-10 succeeds and on 2028-01-09 for an annual-band appliance started 2027-01-10 is refused

### REF-48-AC4: an exceedance in the window refuses the release
- **Given** RC-204 started 2027-01-10 and a stored `leak_rate_rolling` run with state `exceeds` and occurred-at 2027-06-02
- **When** Marcus signs a release on 2028-01-11
- **Then** 422 `release_has_exceedance` lists the run id, nothing changes, and a result of state `unknown` in the window gives 422 `release_results_unknown` instead; a later exceedance and a new follow-up pass on 2027-08-15 allow a new start record that ends the first instance with reason `restarted`

### REF-48-AC5: release succeeds and keeps the history
- **Given** RC-204 with the quarterly instance, four quarterly inspections signed, no `exceeds` result, attestation ticked
- **When** Marcus signs the release on 2028-01-11
- **Then** the flag `ref_inspect_quarterly` is cleared, the instance ends with its history kept, the release record holds the frozen evidence (four periods with result counts) and its hash, and `records.inspectionschedule.released` and `records.packeffect.applied` are written; with no calculation results at all the periods show "no calculation in period" and the release still needs the attestation

### REF-48-AC6: mothball does not pause the schedule (RR18)
- **Given** RC-204 with an active quarterly instance due 2027-04-10, mothballed from 2027-04-01 to 2027-10-01
- **When** the status changes and the due date passes
- **Then** the instance is not paused, due 2027-04-10 stays, the inspection shows overdue on 2027-04-11, and the panel text says the schedule continues while mothballed

### REF-48-AC7: person-only, permission and cross-organization isolation (negative)
- **Given** Alpha's RC-204, a rule action and an AI draft source, an API key, Bravo's administrator, and an Alpha technician without `refrigerant.approve` or `refrigerant.release_schedule`
- **When** each tries to create or sign a start record or a release record, or call `GET /assets/{RC-204}/inspection-schedule`
- **Then** the rule, AI and API-key attempts are 403 `regulated_action_person_only` with `records.regulatedaction.refused`; the technician is 403; Bravo gets 404 with the same body as a missing id; negative control NC1 (Marcus reads, 200) and NC2 (Marcus signs a start, 200)

### REF-48-AC8: replay and concurrency
- **Given** a complete start record ready to sign
- **When** the sign request is sent five times, and separately two coordinators sign two start records for the same follow-up entry at the same moment
- **Then** the first yields one locked record, one flag, one instance and one `records.packeffect.applied`; replays are 409 `record_locked` with no second effect; for the race one wins and the other is 409 `schedule_already_active` (unique `source_ref`); a failing audit writer rolls back the signature and the flag

## Deferred

The method-change workflow (REF-22), the "as of" and "what if" rates (REF-27) and a calendar-year basis for the 82.157 set (content records it; the stricter 12-month anniversary ships, Q-R5-3). The reminder that a follow-up test has passed and no schedule is started is a notification only (`ref_followup_passed_start_schedule`), triggered by R4's hand-off event `refrigerant.exceedance.followup_passed`.
