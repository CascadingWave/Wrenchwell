---
id: CO-R6-5
title: "Calibration list edge cases (never-calibrated first, one row per record, own-date ordering, lists over 2000 rows) and calibration form notes (Next due hint, clear field error on edit)"
module: "Parts, inventory and purchasing (INV) - Calibration (INV-30), Run 5 carry-over"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 and the R2b commit (K299-K310): built and verified red then green (R2 integration, vitest, E2E run6-r2 5/5 with 0 failed requests per page). Partial items stay as the change set section 6 states (Not set up tiles and reports for unbuilt sources). Disposition: resolved, integration and E2E verified."
source: "Runs/Run6/work/grounding_C.md sections 2.12 (lines 145-152) and 2.13 (lines 154-161), section 0 headline 5, section 6; Runs/Run5/work/reviews/verify_1d8b578.md findings 4-6; Runs/Run6/scope.md MUST CARRY IN; Architecture Addendum Run 6 D24, RS11, section 5 round R2"
parent: "CO-R6-5 (Run 5 carry-over, round R2). Review fix round 2 D4 left three edge cases open (they need more than 2000 rows); the calibration form notes were never verified by the verifier. RPT-15 report 3 does NOT use this list."
decisions: ["Addendum D24 (never-calibrated ranks first, conservative)", "RS11", "Addendum D16 (API additive only)", "Addendum D13 and CO-R6-6 (export streaming and cap-before-materialise stay there)", "RS5 (export sites unchanged)"]
owner-overlap: "CO-R6-6 (the same ListAsync feeds the export; materialisation and cap order are CO-R6-6), RPT-15 (calibration due and overdue is built from IInstrumentCalibration.StatusAsync, not from this list), INV-30, CSE-R5-40 (export sites), C1 (failed latest record reads overdue, already fixed)"
screens: ["existing calibration screens: features/parts/cal-list.ts, cal-record.ts, cal-asset.ts (no new screen id; no new route)"]
components: ["CalibrationListOrder (new pure ordering function in Modules.Inventory)", "CalibrationService.ListAsync", "cal-list.ts (client order)", "cal-record.ts (form)", "parts-r4-strings.ts (hint string)"]
---

# CO-R6-5 - Calibration list edge cases and form notes

## Requirement

All items are OPEN on main 04482a9 (re-read 2026-11-09). Round R2; product call "never calibrated is urgent" is ruled conservative (D24, RS11).

### A. List ordering over more than 2000 rows (grounded)

Current code, `backend/src/Wrenchwell.Modules.Inventory/CalibrationService.cs`:
- `:91` `ListAsync(...)`; `:109` `var records = await db.Set<CalibrationRecord>()...ToListAsync(ct);` (every record of every instrument in memory); `:110-122` builds one row per RECORD (`rows.AddRange(mine.Select(r => new CalibrationListRow(r.Id, "record", ...)))`) and one "instrument" row only for an instrument with no record at all.
- `:126-128` `var ordered = rows.OrderBy(r => r.Status == CalibrationStatuses.Overdue ? 0 : 1).ThenBy(r => r.NextDue is null).ThenBy(r => r.NextDue).ThenByDescending(r => r.PerformedOn).ThenBy(r => r.AssetTag); return action == Actions.View ? ordered.Take(2000).ToList() : ordered.ToList();`
- `:132-136` `ExportCsvAsync` calls the same `ListAsync` and checks the cap AFTER the list is in memory (CO-R6-6 owns that).
- Client: `frontend/src/app/features/parts/cal-list.ts:102` `this.rows.set(byNextDue(itemsOf<CalibrationListRow>(...)))` and `parts-r4-models.ts:121-123` `byNextDue` sorts every row by its own `nextDue` (null first), which discards the server's order.

Defects (grounding_C 2.12; verify_1d8b578 findings 4-6), each visible only above 2000 rows except the client re-sort:
1. A never-calibrated instrument has Status `never`, NextDue null: it sorts after every dated row and is cut first by `Take(2000)`. D24 rules it urgent.
2. Rows are per record but Status is per instrument: every history row of an overdue instrument takes key 0, so one instrument with many records can fill the cap and push out other instruments.
3. Non-overdue rows order by each record's OWN NextDue: a superseded old record (next due long past) sorts before a due-soon instrument.
4. (found in this read, not in the verifier) `cal-list.ts:102` re-sorts the server list by each row's own nextDue, so even a correct server order is undone on screen.

**Required behaviour (orchestrator default, to confirm).** The row shape stays one row per record (plus one instrument row for a never-calibrated instrument without records). Define one pure function `CalibrationListOrder` (unit-testable without the database):
- Instrument rank key: 0 for status overdue or never, 1 for due_soon, 2 for current (status from `InstrumentCalibrationStatus`, `CalibrationService.cs:492`, the same source as the asset detail).
- Instrument next due = the NextDue of the instrument's latest APPROVED record (the record `StatusAsync` uses: latest PerformedOn then ApprovedAt); null (never calibrated, or a failed latest record) sorts first inside its rank.
- Headline row of an instrument = its latest record row (or its instrument row). All other rows of the instrument are history rows.
- SELECTION when more than 2000 rows exist for `Actions.View`: take headline rows first in instrument order (rank, next due, asset tag), then history rows in the same instrument order, each instrument's history by its OWN `PerformedOn` descending then record number; the first 2000 are kept. DISPLAY order (and export order) is grouped: instrument order, headline row first, then its history by own date.
- The export (`Actions.Export`) keeps all rows (cap by rule `inventory.export` max_rows 50 000, K253, unchanged) in the same grouped order.
- The screen tells the truth about the cut: when exactly 2000 rows come back it shows "The list shows the most urgent 2000 rows; narrow by site, status or class to see the rest." The endpoint stays a bare array (D16: additive only); the Developer may add a response header `X-Total-Rows`.
- The client stops re-sorting: remove the `byNextDue` call at `cal-list.ts:102` and the helper and its spec case (`parts-r4.spec.ts:96`), keeping server order.

### B. Calibration form notes (`frontend/src/app/features/parts/cal-record.ts`)
- Hint for a failing result. The Next due field (`:115-118`, always tagged optional) has no explanation that a failed calibration takes no next due date; the server refuses it (`CalibrationService.cs:321-328`, `NextDueNotAllowedOnFail`) and requires it for pass or adjusted (`:321`, `NextDueRequired`). Add a hint below the field (id `cr-due-h`, linked by `aria-describedby`): "Required for pass or adjusted. Leave empty if the points show a failure: the result is decided from the points when you save." String added to `parts-r4-strings.ts` next to `nextDue` (`:78`). The field is NOT hidden: the form cannot know the result before the server computes it from the points, and a user editing points toward a pass would lose the field and meet `next_due_required`. The server keeps deciding (rule "server decides").
- Clear a field error on edit. `set(k, value)` (`cal-record.ts:244-246`) and `setPoint(key, field, value)` (`:248-250`) only write the value; the red message (`errs`, `:178`, set at `:322`) stays until the next save. Both must remove the edited key from `errs` (`k`, and `${key}.${field}` for points), and editing any point also removes the general `points` error. No new form key (the MEASURED_FORMS count in `form-keys.spec.ts` is unchanged).

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Walter Fontaine [SME]: an instrument that was never calibrated is the worst case for an auditor, not the best; it ranks with overdue [V D24; grounding_C 2.12].
- Walter [SME]: a calibration list that silently hides rows is a record problem; say when it is cut [INF].
- Gwendolyn Hebert [SME]: she reconciles by instrument, so history rows follow their instrument's latest row [INF].
- The form never says "compliant" or "certified" (class doc `CalibrationService.cs`); the hint is neutral [V].
- Roles and export sites unchanged (inventory.view for the list, inventory.export intersected with view for export, CSE-R5-40). Cap and streaming: CO-R6-6.

## Acceptance

### CO-R6-5-AC1: A never-calibrated instrument survives the cap
- **Given** 2000 instruments each with one current record and one instrument that was never calibrated, all at Site A
- **When** a user with inventory.view requests `GET /inventory/calibration`
- **Then** 2000 rows are returned, the never-calibrated instrument row is first (rank 0), the notice "The list shows the most urgent 2000 rows" is shown, and one current instrument is the row left out

### CO-R6-5-AC2: History rows cannot crowd out another instrument
- **Given** overdue instrument X with 2000 records and overdue instrument Y with 1 record
- **When** the list is requested
- **Then** the first rows are the headline rows of X and Y (both present), then history rows of X by their own PerformedOn descending to fill the cap; Y's headline row is never cut; below 2000 rows the display is grouped, X headline then X history, then Y

### CO-R6-5-AC3: Non-overdue order uses the instrument's current next due
- **Given** instrument X current (latest record next due 2027-03-01, an old 2022 record with next due 2023-01-01), instrument Y due soon (next due 2026-11-20), instrument Z current (next due 2026-12-30)
- **When** the list is requested for 2026-11-09
- **Then** the order is Y, Z, X (rank 1 before rank 2, then next due); X's 2022 history row appears after X's headline row and after Y and Z, not before Y

### CO-R6-5-AC4: The client keeps the server order
- **Given** a server list [never (null), overdue 2026-10-01, due soon 2026-11-20, current 2027-03-01 headline, its 2022 history row]
- **When** `cal-list.ts` renders it
- **Then** the rows appear in exactly that order (the old `byNextDue` would have hoisted the 2022 row to the top); the vitest asserts the rendered order and that `byNextDue` is no longer used

### CO-R6-5-AC5: Export keeps the same order and is not cut at 2000 (sibling)
- **Given** 2500 rows and a user with inventory.export and inventory.view at Site A
- **When** the export is requested
- **Then** all 2500 rows are returned in the grouped order, below the rule cap of 50 000, with one `inventory.export.created` carrying the filter and row count and no rows; a cap set to 1 still answers 422 `export_too_large` (cap-before-materialise is CO-R6-6)

### CO-R6-5-AC6: Failed latest record and status filter (regression)
- **Given** instrument F whose latest approved record failed (no next due), and a request with status=never
- **When** the list is requested without and with the filter
- **Then** F reads overdue and ranks with rank 0 (the C1 fix stays), status=never returns only never-calibrated instrument rows, and every row's status equals `StatusAsync` for that instrument

### CO-R6-5-AC7: Site and tenant scope (negative)
- **Given** a user with inventory.view at Site A only, and a user of organization B
- **When** each requests the list and the first requests a Site B instrument id
- **Then** the first sees Site A instruments only (counts and cap computed after scope), gets 404 for Site B, and B gets 404 and sees none of A's rows; an empty site returns an empty list with no notice

### CO-R6-5-AC8: Next due hint on the form
- **Given** the calibration form (create and edit draft)
- **When** it renders, with points that the user has not yet saved
- **Then** the hint text below Next due is present and linked by `aria-describedby`, the field is still shown and still accepts a date, the field is still tagged optional as before, and a save with a date on a failing result still shows the server's field error (server decides)

### CO-R6-5-AC9: Field error clears on edit
- **Given** a 422 with a `nextDue` field error (`next_due_not_allowed_on_fail`) and a second 422 on a point field after another save
- **When** the user types in Next due, then edits the erroring point field
- **Then** the Next due error element (`cr-due-e`) and `aria-invalid` disappear at the first keystroke, the point error disappears when that point is edited, the general points error clears on any point edit, other errors stay until their own field is edited, and the next save shows fresh server errors if any remain

## Spec-accuracy notes
- grounding_C 2.12 treats the cut as a server issue only; the client re-sort at `cal-list.ts:102` also defeats the order (finding 4 above). The fix list includes it.
- The "one row per record" in the registry line is kept as the row shape; the fix is in selection and order, not in the row model. If the orchestrator wants one row per instrument, `CalibrationListRow` changes and the history is reached from the instrument detail instead.
- No total is returned by the bare-array endpoint; the notice keys on exactly 2000 rows (a coincidence at exactly 2000 is harmless wording).

## Out of scope here
Streaming or cap-before-materialise for the export (CO-R6-6); a calibration compliance report (RPT-15 report 3, from the status function); changing calibration statuses or the C1 rule; hiding Next due; client-side derivation of the result.

## Test notes
unit: `CalibrationListOrder` with the fixtures above, selection versus display order. integration: `Run5\R4CalibrationTests.cs` (2001-row, history-flood and old-record fixtures; query count not asserted here), export order, site/tenant. frontend vitest: `parts-r4.spec.ts` (rendered order, hint, error clearing; remove the `byNextDue` case). structural: unchanged form-key count (`form-keys.spec.ts`), no event or migration added.
