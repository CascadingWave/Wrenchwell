---
id: FLT-62
title: "Licensee-defined state or local inspections"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R5"
status: Resolved
source: "F4 file row FLT-62 (no FG id); grounding G4 (FLT-62)"
tag: REUSE
decisions: ["FL1", "FL16", "FL25", "FLD7", "PEN-42"]
owner-overlap: "WOM-50 (regulatory inspection tracker, Closed), FLT-35 (periodic inspection PM), FLT-41 (state or jurisdiction program), PEN-42 (derived validity)"
screens: []
components: []
---

# FLT-62 - Licensee-defined state or local inspections

## Requirement

**Licensee-defined state or local inspections.** State or local vehicle inspection programs are entered by the licensee as items in the regulatory inspection tracker (WOM-50) with their own interval and source; the pack ships none.

Priority (F4 file): Should (Pack-2)

Source (F4 file): CORE WOM-50; REG analysis open points (state and local programs)

Open question (F4 file): none

## Grounding

Tag: REUSE. Everything is built: the licensee defines the program as a regulatory PM schedule or enters an existing certificate; the pack contributes nothing. NET-NEW: a structural test that the Fleet pack ships none, and an onboarding note.

- WOM-50 tracker: `app.inspection_instance` (M051:150) with `authority`, `citation`, `requirement_name`, `hard_max_local_date`, `inspector_*` (internal or contractor, company, qualification ref), certificate number, file and expiry, `valid_through_local_date`, `next_due_local_date`, `reminder_days`.
- `source = entered` for an existing certificate (sealed on entry, `ck_inspection_instance_entered`, `Scheduling/InspectionService.cs:612` `AddExistingAsync`); `generated` through a regulatory PM schedule (`pm_schedule.regulated`, hard maximum with unit days, weeks, months or years: `M047_PmCore.sql:92,135-139`; requires citation and effective date).
- Define with `scheduling.create`, protected edits with `scheduling.approve` (`docs/requirements/entries/WOM-50.md`).
- Valid-through derivation (PEN-42, `Scheduling/ValidityDeriver.cs`): `end_of_month_plus_months`, `performed_plus_days`, `inspection_hard_max`.

Spec-accuracy findings:
- F4-FLT-62 cites WOM-50 correctly (Run 4 Closed). FG7 for FLT-41 (12 months from the last day of the month) is built as `end_of_month_plus_months` (PEN-42).
- F4-FLT-62 "own interval and source": the interval is a PM schedule with `source_citation`; the authority text is `authority` and `citation` on the requirement snapshot. No pack-side field is needed.

## Design

- No code. Pack content: the Fleet pack ships NO state or local program (no `pm_definitions` or inspection items with a state or local authority). Structural test over the Fleet pack file fails naming any `pm_definitions` item whose `authority` is not the federal periodic and bus test items of FL7 and FL15, and any starter item with the text "state" or "local" program (Pack Rule: structure only, no standards text).
- Onboarding note (pack content text shown on the vehicle file screen and the pack notice, FL26): "State and local inspection programs are entered by you in the inspection tracker with your own interval and source. This product ships none and does not say which apply." Counted as pack content with the `unverified` marker until counsel reads it (owed check).
- How the licensee does it (acceptance material): `scheduling.create` defines a regulatory PM for the vehicle class or a vehicle with interval, authority and citation entered by the licensee; or `AddExistingAsync` enters a passed certificate. The vehicle valid-through reads the latest passing instance through PEN-42; the board (FL22) lists "state program: valid through <date>" without the word compliant.
- Audit: existing WOM-50 and PM events (no new event). Retention: inspection records follow the existing inspection retention; the Fleet vehicle file retention default applies when entered on a vehicle (FL6). RS: none new (no change to signatures or roles).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the customer knows which state sticker applies; the shop only needs a place to track it.
- Walter Fontaine [SME]: do not ship a list of programs; a wrong default is a wrong legal statement.

## Acceptance

### FLT-62-AC1: licensee tracks a state program with its own interval and source (source acceptance)
- **Given** Fleet on at Yard 1, and Dana Whitfield with `scheduling.create`
- **When** on 2027-01-11 she defines a regulatory PM "State program X annual" for TRK-14 with interval 12 months, authority "State DMV program X", citation entered by her, and enters the passed inspection performed 2027-03-10 as certificate "SP-5521"
- **Then** the tracker shows the item with authority and citation as entered, `valid_through_local_date` 2028-03-31 (end of March 2027 plus 12 months, derivation `end_of_month_plus_months`), next due 2028-03-31, and the Fleet pack contributed no row

### FLT-62-AC2: the pack ships none (structural)
- **Given** the Fleet pack file version 1.0.x and the Safety pack files
- **When** the structural test scans `pm_definitions`, inspection items and starter content of the Fleet pack
- **Then** it finds no state or local program, no jurisdiction name and no program list; adding one (control) fails the test naming the item

### FLT-62-AC3: defining or editing needs the right verbs (negative)
- **Given** user Luis Ortega with `scheduling.view` only
- **When** he defines a state-program PM and, separately, Dana (with `scheduling.create` but not `scheduling.approve`) edits the hard maximum of an existing one
- **Then** the first answers `403` and the second answers `403` (protected edit needs approve); no row changed

### FLT-62-AC4: an entered certificate cannot be edited after sealing
- **Given** the certificate "SP-5521" entered and sealed
- **When** a user edits its performed date
- **Then** the edit is refused as sealed (existing refusal) and a dated addendum with reason can correct it; the original date stays

### FLT-62-AC5: isolation with negative control
- **Given** Alpha's program item on TRK-14 and Bravo's user, and an Alpha user at another site
- **When** each reads the item id and the tracker list
- **Then** both get `404` for the id and no row in the list; control NC1 (Alpha in-site user sees it) and NC2 (Bravo defines its own item and sees only that)

### FLT-62-AC6: audit
- **Given** the definition in AC1
- **When** saved
- **Then** the existing PM-schedule and inspection-entry audit rows (user, time, old and new, source `ui`) are committed in the same transaction

## Deferred

None. The pack ships no program by design; the licensee's counsel decides which programs apply.
