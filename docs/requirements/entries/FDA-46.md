---
id: FDA-46
title: "Record quality rules on pack records (late entry, indelible)"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-46; grounding G5 (FDA-46); Addendum PD20, PD24; spec R8 3.1.1, 3.1.2, 4.1"
tag: PARTIAL
decisions: ["PD20","PD24","PD1","D10a","WOM-42 pattern","RC11 of Run 14"]
owner-overlap: "FDA-26 (R6, calibration late flag), FDA-39 and FDA-42 (R7 closure), FDA-47, FDA-48, FDA-56"
screens: ["food/records/:type/new", "food/records/:type/:id"]
components: ["occurrence block on every Food work-record layout","setting food.late_margin_minutes (protected)","FoodRecordQualityTests (structural)","PackRecordService.OccurrenceAsync","audit client_time evidence"]
---

# FDA-46 - Record quality rules on pack records (late entry, indelible)

## Requirement

Pack records hold actual values and observations, are legible, are indelible after closing (changes by addendum), and are created at the time of the work: occurred-at and recorded-at are both stored; a gap over the admin-set margin flags a late entry and needs a reason. Acceptance (F2): a record entered the next day shows the late-entry flag; a closed record cannot be overwritten. Priority: Must (Pack-1). Source: 21 CFR 117.305(a) to (e) (citation only); WOM-42, WOM-30. Open: F2 disagreement 4 (margin).

## Grounding

- Layout `occurrence` block: occurred-at field (else now), future tolerance, late margin from a pack setting the layout names, reason field, 422 with the layout's code; flag and reason written once (`Retention/PackRecordService.cs:228-231,303-340`, re-read). Closed regulated record: 409 `record_sealed` with one refusal row (`:420-430`, re-read).
- The core calibration record lacks it; R6 (FDA-26) adds occurred-at, recorded-at and late flag by columns. R8 verifies, does not build, that part.
- Closing the record is a status; indelible is the seal trigger plus addenda only (Run 12 B-31).

## Design

- Every Food work-record layout carries an `occurrence` block with `margin_setting: food.late_margin_minutes`, future tolerance 5 minutes, a reason field and layout refusal codes (spec 3.1.1). Default margin 60 minutes is DATA in `food_quality.pack.json`, protected (second administrator), listed under Rulings for Owner (SME item, F2 disagreement 4).
- One table-driven structural test reads every Food record type and layout of every content file and fails with the list of types lacking a key; types added by later rounds are covered automatically.
- Server time is the time of record. `X-Client-Time` and offset are stored only in the create audit row (PD20); they never move occurred-at, recorded-at or the late flag.
- No request may carry recorded-at, the late flag or a late reason except the reason field of the layout (DTO scan).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Quality lens (Walter Fontaine persona): any gap over the margin is flagged, always [SME]. Floor lens (Rosalie Thibodeaux persona): the margin must allow end-of-shift entry without a lecture, so it is the administrator's number, not a code value [SME]. Calibration lens (Anil Raman persona): occurred-at is the time of the work, never the save time [SME].

## Acceptance

### FDA-46-AC1: next-day entry shows the late flag
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, the late margin 60 minutes, and Tom Becker (technician) who did a sanitation record at 2027-03-02 14:00
- **When** Tom enters it at 2027-03-03 09:00 with occurred-at 2027-03-02 14:00 and no reason, then again with the reason "Shift ended before entry"
- **Then** the first call is 422 with the layout's late code and `lateMarginMinutes` 60 and nothing is stored; the second stores the record with `late_entry` true, the reason, occurred-at 14:00 and recorded-at 09:00 from the DB clock

### FDA-46-AC2: future time and device clock skew
- **Given** Tom's phone clock is one day ahead and sends `X-Client-Time` 2027-03-04 09:00 while the server time is 2027-03-03 09:00
- **When** he creates a record with occurred-at 2027-03-03 09:30 (30 minutes ahead), then another with occurred-at now
- **Then** the first is 422 with the layout's future code (tolerance 5 minutes), the second succeeds with recorded-at from the server clock; the audit row of the second holds the client time as evidence only and the late flag is computed from occurred-at against the DB clock

### FDA-46-AC3: a closed record cannot be overwritten (negative)
- **Given** a closed regulated Food record signed by Aisha Khan
- **When** Tom edits a field, then moves its status out of closed, then adds an addendum
- **Then** the edit and the status move are 409 `record_sealed` with one refusal row each in their own unit, and the addendum is accepted as a new row that names the original; the original fields are unchanged

### FDA-46-AC4: tenant isolation with a control
- **Given** Alpha's record and Nadia Cole (Administrator of organization Bravo) with a record of the same title and type at a site of Bravo
- **When** each reads and posts an addendum on the other organization's record id
- **Then** both get 404 with the same body as an unknown id and nothing changes; control: Tom at Plant 1 reads Alpha's record, 200

### FDA-46-AC5: replay and concurrency give one record
- **Given** a create with operation id OP-46 and `source_ref` "tom-0302-a" sent from two devices at the same instant, five times in all
- **When** all calls are processed
- **Then** exactly one record exists with one occurrence stamp and one audit row, the other calls answer the same record with 200, and the late flag is not re-computed on a replay

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA46_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
