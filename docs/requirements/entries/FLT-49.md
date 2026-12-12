---
id: FLT-49
title: "Roadside inspection report disposition"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-49 (F4-G); grounding G4 (FLT-49); gaps FG13 and FG14 named in G4"
tag: PARTIAL
decisions: ["FL1", "FL6", "FL21", "FL23", "FL26", "FL30"]
owner-overlap: "PMS-21 (clocks), PMS-22 (reminders), PMS-05, WOM-50, PEN-01/02/10 (clock and review task), FLT-22 (12-month copy retention, R3), FLT-28 (violations corrected through the DVIR flow), FLT-58, FLT-52, FLT-50"
screens: ["Pack records (existing generic list and detail; entries section)", "Clocks (existing)"]
components: []
---

# FLT-49 - Roadside inspection report disposition

## Requirement

**Roadside inspection report disposition.** A record for the Driver Vehicle Examination Report: inspection date, driver, vehicle, violations noted. Three pack clocks (PMS-21, start event = inspection date): (1) the driver delivers a copy to the carrier at the next terminal or facility, or, if no arrival is scheduled within 24 hours, transmits it at once; the pack shows a "copy received" tick and a reminder; (2) violations are corrected through the DVIR flow (FLT-28); (3) **within 15 days following the inspection date** an authorized official certifies that all violations noted were corrected (name, title, date), and returns the form to the issuing State agency if requested; a copy is kept 12 months from the date of the inspection (FLT-22). Counting of the 15 days (start day, non-working days) is pack data "to be set with a practitioner" (PMS-21). Extension point: PMS-21, PMS-05, WOM-50, PMS-22.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.9(b), (d)(1) to (3)(ii); CORE PMS-21, PMS-22

Open question (F4 file): Does the 24-hour rule need a different reminder when the driver is away from coverage? (fleet person)

## Grounding

Tag: PARTIAL. REUSE: pack record with date, user, asset and document fields, entries, addenda, lock on signing, the pack clock and review task templates, reminders. NET-NEW (additive): the clock handler gains hours (and working days) and per-template counting keys, an event start read from a record field, and a retention anchor read from a record field.

- Clocks from pack data: Work/PackClockReviewTemplates.cs; validator `Units = [Days, Months]` (:36), so no hours; materialized versions hard-code `CapAnchor = Start, StartDayCounts = false, EndInclusive = true, Roll = None` (:205). `ClockUnits.All` includes `working_days` (Work.Contracts/ClockContracts.cs:22); hours is `ClockHourUnit.Hours` (ClockRun9Contracts.cs:13).
- A regulated clock needs `hard_max_months` (:82-83), so a 15-day limit cannot be a regulated clock in this handler; non-regulated is allowed.
- Event start: Work/ClockEventStarter.cs:149 `occurred = Instant(payload?["occurred_at"]) ?? row.OccurredAt`. The `records.packrecord.created` payload (Retention/PackRecordService.cs:156-158) carries no `occurred_at`, so a late-keyed roadside report starts its clock at entry time. Event code `pack_record_created` exists (ClockRun9Contracts.cs:204); the review task subject kind is `pack_record`.
- Retention anchor sources are closed, created, pack_record.closed, pack_record.signed, asset.retired, asset.disposed, permit.cancelled (Retention/RetentionAnchors.cs:34); no "date field of the record" source.
- Reminders: PMS-22 `ReminderService` has item type `clock` (Data/HandWritten/Run4PmGeneration.cs:126).

Findings:
- F4-FLT-49a: PMS-21 "start event = inspection date is data" is not true today: the handler fixes the counting basis and the start reads `payload.occurred_at`, which pack record created does not write.
- F4-FLT-49b: the 24-hour rule needs hours, which the pack handler does not support.
- F4-FLT-49c: FLT-22 says the copy is kept 12 months from the inspection date; the anchor from a field does not exist (the entry date `created` would be wrong for a late-keyed report).
- F4-FLT-49d: how the 15 days are counted is a practitioner question (FL21, FL30); the pack ships a stated default marked `unverified`, as data, and the product does not decide it.

## Design

- Record type `roadside_inspection` (FL1): regulated, layout, lock on signing, addenda only. Fields: `inspected_at` (datetime, site-local, required; the event start and the retention anchor), `driver` (`user_ref`, or `driver_name` text when the driver is not a user), `vehicle` (`asset_ref`, correctable by addendum, FL23), `report_number` (text), `arrival_within_24h` (bool, "a copy can reach the carrier at a terminal within 24 hours"), `copy_received_on` (datetime), `certified_by_name`, `certified_title` (text), `certified_on` (date), `returned_to_agency_on` (date, optional), `report_document` (document_ref). Entries: `violation` (description, status `open` or `corrected`, linked defect work order or DVIR defect). Statuses: `noted` (open), `copy_on_file` (guard: `copy_received_on` present), `certified` (closing). Closing needs `certified_*` present at signing, and `close_requires all_in_status` over `violation` = `corrected`; signing slot 1 (meaning "violations certified corrected", role Supervisor or Approver).
- Handler change (Work, additive, generic; FL21): (a) `Units` gain `hours` and `working_days`; (b) per-template keys `start_day_counts` (default false), `end_inclusive` (default true), `roll` (default none), read instead of the hard-coded values; (c) layout key `occurred_at_field` names the field whose value is the record's occurred-at; Retention writes `occurred_at` into the created and status-changed payloads from that field, and `ClockEventStarter` already prefers it. Subject kind stays `pack_record`. Hours count elapsed time from the instant; days count site-local calendar days.
- Clock templates (pack data, non-regulated because the source limits are days and hours): `roadside_copy_delivery`, unit hours, 24, start event `pack_record_created` at `occurred_at`, stopped by status `copy_on_file`; `roadside_certification`, unit days, 15, `start_day_counts` false, `end_inclusive` true, `roll` none, due at the end of the due date in the site time zone, stopped by the signing of the record; both carry the `unverified` marker and the note "counting to be set with a practitioner". Review task `roadside_violations_corrected` (subject `pack_record`, due with the certification clock, closes when every `violation` entry is `corrected`). Reminders through PMS-22 `clock` items before due, with the manifest notification type `roadside_clock_due` to the fleet manager role at the site.
- Late keying: a clock whose start instant is already past its limit on creation starts as breached, flagged `started_late`; event `records.roadside.clock_started_late` (due instant, entry instant); the existing clock breach event also fires.
- Retention (pack data, FL21, FL6): `period_value 12`, `period_unit month`, `anchor_event pack_record.field:inspected_at` (new additive anchor source, Retention: the site-local date of a named layout field of the record's effective values), floor 12 months with the Run 12 acknowledgment; `purge false`.
- Endpoints (existing): `POST /pack-records` (`pack_records.create`), `POST /pack-records/{id}/entries` and `PATCH .../entries/{entryId}/status` (`pack_records.edit`), `POST /pack-records/{id}/status` (`pack_records.edit`), `POST /pack-records/{id}/sign` (`pack_records.sign`); the corrective work order route for each violation. No new route. Audit: existing `records.packrecord.*`, `records.packsignature.signed`, `records.retentionstamp.anchored`; new `records.roadside.clock_started_late`. RS (signatures, retention): person-only; the 12-month floor lowers only with the acknowledgment.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Marcus Delacroix [SME]: clocks that start at the moment someone typed the report are wrong the first time a report is keyed two days late; the start must be the inspection time.
- Rosalie Thibodeaux [SME]: a driver with no signal sends the copy when coverage returns; the reminder must say "transmit at once", not scold.

## Acceptance

### FLT-49-AC1: the clocks start at the inspection time, not the entry time (source acceptance)
- **Given** the Fleet pack on at Depot North (America/Chicago) and fleet clerk Colette Arceneaux with `pack_records.create`
- **When** on 2027-03-12 at 09:00 she records a roadside report with `inspected_at` 2027-03-10 08:15 for vehicle 114, driver Luis Ortega, `arrival_within_24h` false, two violations
- **Then** the delivery clock's due instant is 2027-03-11 08:15 and the certification clock's due date is 2027-03-25 (start day not counted, end day included), the delivery clock is created breached with `started_late` and `records.roadside.clock_started_late` is written, and the review task for the violations is due 2027-03-25

### FLT-49-AC2: copy received stops the delivery clock
- **Given** the record of FLT-49-AC1
- **When** Colette sets `copy_received_on` 2027-03-12 09:30 and changes the status to `copy_on_file`, and separately tries `copy_on_file` with the field empty
- **Then** the first stops the delivery clock with `records.packrecord.status_changed`; the second answers 409 `required_field_missing` naming `copy_received_on` and the clock keeps running

### FLT-49-AC3: certification needs every violation corrected, and the name, title and date (negative)
- **Given** one violation `corrected` (linked to DVIR defect work order WO-2027-0431) and one `open`
- **When** supervisor Gina Broussard signs certification on 2027-03-20 with name, title "Fleet Manager" and date 2027-03-20, then again after the second violation is corrected without the title
- **Then** the first answers 409 `status_clearance_required` listing the open violation; the second answers 422 `required_field_missing` naming `certified_title`; with all present the record is signed, locked and closed, the certification clock stops and the review task closes

### FLT-49-AC4: the copy is retained 12 months from the inspection date
- **Given** the signed record with `inspected_at` 2027-03-10 08:15 entered on 2027-03-12
- **When** the daily anchored pass runs on 2027-03-21
- **Then** a stamp with review date 2028-03-10 is written from the field date, not from 2027-03-12 (`records.retentionstamp.anchored`, source `pack_record.field:inspected_at`); an administrator lowering the 12 months to 6 without the acknowledgment answers 422 `retention_period_below_floor`

### FLT-49-AC5: hours and counting keys are data, and a bad template is refused (handler change)
- **Given** an administrator loading clock data with unit `hours` value 24 and another with unit `fortnights`
- **When** the pack content loads
- **Then** the hours template is accepted (non-regulated); `fortnights` is refused at load with a message naming the unit list (`days`, `months`, `hours`, `working_days`); a regulated template with hours is refused (a regulated clock needs `hard_max_months`)

### FLT-49-AC6: person-only and isolation with negative controls
- **Given** Alpha's roadside record, an AI actor, a rule trying `set_field` on the record, an administrator of Bravo and an Alpha user at Depot South only
- **When** the AI actor signs, the rule runs, and Bravo and the Depot South user call `GET /pack-records/{id}`
- **Then** the AI call is refused 403 `regulated_action_person_only` (one `records.regulatedaction.refused` row), the rule result is `denied_regulated`, both reads answer 404 with the unknown-record body; negative control NC1 (Colette reads, 200) and NC2 (Colette adds an addendum, 200)

## Deferred

The counting of the 15 days (start day, non-working days) ships as a stated default marked `unverified`; the value "to be set with a practitioner" is an owed human check (FL21, FL30), not a build blocker. A different reminder for a driver away from coverage is the F4 open question and is recorded only.
