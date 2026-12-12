---
id: FLT-41
title: "State or equivalent inspection programs with valid through at the end of the month plus twelve months"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-41 (F4-E), FG7; F4 open question 12; grounding G3 (FLT-41)"
tag: REUSE
decisions: ["Run 13 Addendum FL16", "Run 13 Addendum FL25", "Run 13 Addendum FL1", "PEN-42", "D30"]
owner-overlap: "WOM-50 (regulatory inspection tracker, performing side), PMS-03, FLT-36 (layout pattern), FLT-22 (retention), FLT-52 (R4 board), FLT-62 (licensee-defined programs, R5)"
screens: ["Pack record detail (existing, type state_program_inspection)"]
components: []
---

# FLT-41 - State or equivalent inspection programs

## Requirement

**State or equivalent inspection programs.** An inspection type "state or jurisdiction program" records the program name, the date passed, and the **valid-through date computed as 12 months starting from the last day of the month in which it was performed** (pack data, PLT-37), and an attachment. Which programs qualify (396.23: determined by the Administrator to be as effective) is a customer and counsel decision; the product has no list. Extension point: WOM-50 (regulatory inspection tracker), PMS-03. **CORE GAP FG7.**

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.17(f); 396.23(a)(1), (a)(2); CORE WOM-50

Open question (F4 file): Which programs may early customers rely on? (counsel)

## Grounding

Tag: REUSE (FG7 is built; no code change in this entry).

- Derivation `end_of_month_plus_months`: `EndOfMonth(performed.AddMonths(amount))` (`Scheduling/ValidityDeriver.cs:~Derive`); a 14 March performance plus 12 gives 31 March of the next year, leap February handled.
- Data: organization rule set `assets.validity.<record type>` keys `derivation`, `months`, `requires_all_passed`, `lead_days` (`ValidityDeriver.cs:32-40`, test fixture `tests/.../Run9/R6Support.cs:39`), shipped through the existing `ruleSets` manifest key.
- Record: derives on close and on a field addendum (`IPackRecordLifecycle.ClosedAsync`, `FieldAmendedAsync`), supersede never edit, reminders `assets.validity.reminded` at `lead_days`, view `GET /assets/{id}/validity`.
- The field must be literally `performed_on` (`PerformedField`, `ValidityDeriver.cs:40`); the record must be closed and have an asset (`:63`).
- The tracker side (performing the inspection, authority, certificate) is `InspectionService`/`inspection_instance` (WOM-50 entry Closed).

F4- findings:
- F4-FLT-41a: F4 lists FG7 as a core gap for this row; it is built (PEN-42-AC1..AC6).
- F4-FLT-41b: F4 cites WOM-50; the tracker is `InspectionService`; the pack record route is simpler for "date passed plus attachment" and is used here.
- F4-FLT-41c: no retention default is stated for this record in the F4 table (FLT-22); it ships `keep` with no floor stated, anchored on close, and the vehicle packet lists it; counsel decides.

## Design

- Pack content only: record type `state_program_inspection` (pack record, not regulated, status `recorded` closing), layout v1: `performed_on` (date, required), `program_name` (text, required, free text; no program list shipped, FL25), `scan` (document_ref, required to close), `note` (text). A person closes it (`POST /pack-records/{id}/status`, `pack_records.edit`); closing a record missing a required field is refused 422 `fields_invalid` naming it.
- Rule set `assets.validity.state_program_inspection` via `ruleSets`: `derivation: end_of_month_plus_months`, `months: 12`, `requires_all_passed: false`, `lead_days: 30`. Citation `396.17(f)` as data, marked `unverified` (FLT-09).
- PM interplay: by default the state program record does NOT advance the periodic inspection PM (FLT-35 `completion_sources` lists only the periodic report). A customer that relies on a state program adds the record type to the PM's completion sources through the protected approval path (FLT-56); the board (R4) shows both valid-through dates. Recorded as an open point for the customer and counsel (F4 open question 12).
- Endpoints (existing): `POST /pack-records`, `PATCH`, `POST /pack-records/{id}/status` (`pack_records.edit`), `GET /assets/{id}/validity` (`assets.view`). No new route, no new table, no migration.
- Audit (reused, same transaction): `assets.validity.derived`, `assets.validity.superseded`, `assets.validity.reminded`, `records.packrecord.created`, `records.packrecord.closed`, `records.packaddendum.added`. Retention: `state_program_inspection`, keep, anchor `pack_record.closed`, no floor stated. RS (retention): no standards text, no list of qualifying programs.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the state program counts to the end of the month, the own-shop inspection to the day; the vehicle shows both and does not pretend they are the same count.
- Walter Fontaine [SME]: the product has no list of qualifying programs and must not grow one; the customer and counsel decide which program is equivalent [INF].

## Acceptance

### FLT-41-AC1: valid through is the end of the month plus twelve months (source acceptance)
- **Given** vehicle TRK-101 and a `state_program_inspection` record with `performed_on` 2027-03-14, program "State annual inspection", and a `scan` attached
- **When** a user closes it on 2027-03-15
- **Then** valid through is 2028-03-31, `assets.validity.derived` is written, and the validity view shows the program name and date

### FLT-41-AC2: leap February and a correction by addendum
- **Given** a second record with `performed_on` 2027-02-10, and the first record corrected by addendum to `performed_on` 2027-04-02 with the reason "wrong date keyed"
- **When** each is processed
- **Then** the second derives valid through 2028-02-29; the first's row is superseded and the new row reads 2028-04-30 (`assets.validity.superseded`), the original value staying beside the addendum

### FLT-41-AC3: a record missing required fields cannot close (negative)
- **Given** a record with no `scan`
- **When** a user closes it
- **Then** the answer is 422 `fields_invalid` naming `scan`, nothing is derived, and the record stays open

### FLT-41-AC4: reminder at the lead time
- **Given** the derived valid through 2028-03-31 and `lead_days` 30
- **When** the reminder sweep runs on 2028-03-01
- **Then** one `assets.validity.reminded` row is written and one notice is sent; a second run the same day writes none (idempotent)

### FLT-41-AC5: the state program does not advance the PM by default
- **Given** TRK-101's periodic PM with hard maximum 2028-01-10 and the closed state program record of AC1
- **When** the PM is read
- **Then** the PM is unchanged (it completes only from a periodic report), and the vehicle shows the state program valid through 2028-03-31 beside the PM date

### FLT-41-AC6: isolation with negative control
- **Given** Alpha's record and validity row, a user of organization Bravo and an Alpha user outside Depot North
- **When** each calls `GET /assets/{id}/validity` and the record id
- **Then** both get 404 with the same body as an unknown id; negative control NC1 (Alpha user reads 2028-03-31) and NC2 (Alpha user closes a second record, 200)

## Deferred

None. Licensee-defined state and local programs with their own interval are FLT-62 (R5).
