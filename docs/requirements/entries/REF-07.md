---
id: REF-07
title: "Full charge completeness check"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-07 (S84 84.106(l)(1); DG6; SME:CL); grounding G1 (REF-07); Run 14 Addendum RR1, RR25"
tag: PARTIAL
decisions: ["RR1", "RR4", "RR25", "FL22"]
owner-overlap: "REF-04 and REF-10 (the incomplete flag), REF-02 (the content date), REF-68 (R7: data-quality items are a derived report source that reads this evaluator), AST-07 and DG6 (needs_completion and the data-quality dashboard, built)"
screens: ["Appliances (refrigerant/appliances, incomplete and late filters)", "Incomplete appliances report (existing reports route)", "Dashboard tile refrigerant.incomplete_appliances"]
components: ["ApplianceCompletenessService", "report source pack_refrigerant_appliances", "report definition refrigerant_incomplete_register", "dashboard tile refrigerant.incomplete_appliances", "GET /refrigerant/appliances?incomplete=true&late=true", "DataQualityRecorder missing_field (as built)"]
---

# REF-07 - Full charge completeness check

## Requirement

**Full charge completeness check.** Covered appliances with no full charge, no method, no category or no installation date are listed in the data-quality dashboard (DG6). The pack states the source dates: full charge determined by Jan 1, 2026 or upon installation for appliances installed on or after that date [V S84 84.106(l)(1)].

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.106(l)(1); DG6; SME:CL

Open question (F5 file): none

Acceptance (F5 file): an appliance installed 1 March 2026 with no full charge shows as late against that rule; the list is exportable.

## Grounding

Tag: PARTIAL.
- The incomplete flag exists on every asset: `app.asset.needs_completion` (M008:121) set for a quick create or a technician create (`AssetService.cs:171-174, 201`), listed and resolved through `DataQualityRecorder` kind `missing_field` with a `detail` object (`Modules.Assets/DataQuality.cs:19, 45-54`; resolve at `AssetService.cs:373`). The kinds are a closed CHECK list of ten (`data_quality_item_kind_check`, M051): `missing_field` is enough, no new kind.
- Pack report and dashboard sources are CODE: manifest `report_definitions` items `{code,name,source,family,citation}` and `dashboard_tiles` `{code,label,source,...}` name a registered source (`Modules.Reporting/PackReportingHandlers.cs:59, 71`; Fleet uses `pack_fleet_board`). No generic "assets where an attribute is missing" source exists. FL7 and FL22 are the precedent (a registered source in code over pack data).
- Exportable list: report definitions export through the existing export service (Run 6 and 7).
- F5-REF-07-2: the late rule needs the content date (rule value `full_charge_determination_date`) and `asset.install_date`; no date is written in code (REF-02).

F5-REF-07-1: "DG6 data-quality dashboard" is `app.data_quality_item` plus RPT-18; the completeness check is a pack report source and tile, and may also write `missing_field` items, as the Fleet board did. REF-68 (R7) is derived on the same evaluator.

## Design

- `ApplianceCompletenessService.EvaluateAsync(asset, asOf)` (spec 4.7): scope appliances whose rule set is not `none` (undetermined is included, with the advisory verdict); missing items `full_charge`, `charge_method`, `category`, `install_date`, and `rule_set` when undetermined; `late = no full charge value effective on or before the site-local today AND due < today` with `due = max(install_date, full_charge_determination_date of the chosen or likely set)`. A set with no content date gives `late: null` and the screen says "no content date". Nothing is stored; every read recomputes from the attributes and the content in force.
- Registered report source `pack_refrigerant_appliances` (columns appliance, equipment, class, site, missing items, rule set, late), report definition `refrigerant_incomplete_register`, tile `refrigerant.incomplete_appliances` ("not set up" when the pack is on and no appliance exists), list route `GET /refrigerant/appliances?incomplete=&late=` (`refrigerant.view`). Export by the existing report export (CSV). Reports obey the caller's site grants.
- Quick-created appliances keep writing the existing `missing_field` data-quality item; the evaluator resolves nothing and writes nothing.
- The statement of the source dates is data: the screen help shows the two content dates with their citation and the label "unverified" from the content status.
- Audit: none for reads; reused `asset.created` and the data-quality events. Retention: none (derived).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the charge is the denominator of every rate; an appliance with no charge breaks every later result, so it belongs on a list a manager sees [INF].
- Anil Raman [SME]: completeness is asset data quality; keep it on the existing dashboard pattern rather than a new one [INF].

## Acceptance

### REF-07-AC1: installed 1 March 2026 with no full charge shows as late (source acceptance)
- **Given** content `full_charge_determination_date` 2026-01-01 for the 84 set, appliance "RTU-9 circuit A" with install date 2026-03-01, rule set `rule_84_106`, no full charge, and Dana Whitfield
- **When** she calls `GET /refrigerant/appliances?incomplete=true&late=true` on 2026-03-02 and on 2026-02-28
- **Then** on 2026-03-02 the row appears with `missing: [full_charge, charge_method, category]` and `late: true` (due date 2026-03-01); on 2026-02-28 the row appears with `late: false`

### REF-07-AC2: an appliance installed before the content date is due on that date
- **Given** appliance "RTU-2 circuit A" installed 2025-06-01, rule set `rule_84_106`, no charge
- **When** the list is read on 2025-12-31 and on 2026-01-02
- **Then** `late` is false then true (due date 2026-01-01 from content); changing the content date in a newer content version (adopted) changes the answer from its effective date and a test with content date 2026-06-30 shows false on 2026-01-02

### REF-07-AC3: the list is exportable and obeys the site grant
- **Given** three incomplete appliances at Plant 1 and one at Plant 2, Dana with Plant 1 only, and an auditor with reports.export
- **When** Dana runs the report `refrigerant_incomplete_register` and exports it, and the auditor exports it for both sites
- **Then** Dana's CSV has the three Plant 1 rows with the columns and no Plant 2 row, the auditor's has four, and the tile shows 3 for Dana; a user with no refrigerant.view and no reports.view gets 403

### REF-07-AC4: completing the record removes the item; quick create is flagged
- **Given** Tomas Reyes' quick-created "WC-2 circuit 1" (needs completion) with rule set undetermined
- **When** Dana sets the charge 40, method `nameplate`, category `commercial_refrigeration`, install date 2024-05-01 and rule set `rule_84_106`, then marks the asset complete
- **Then** before: the row lists five missing items, the `missing_field` data-quality item exists and `needsCompletion` is true; after: the row is not on the incomplete list, the data-quality item is resolved by the existing complete action, and an appliance with rule set `none` is on no list unless `includeNone=true`

### REF-07-AC5: unknown is not zero; undetermined shows the advisory (negative)
- **Given** an appliance with rule set undetermined, no charge, no GWP and a blend
- **When** the list and the summary are read
- **Then** the full charge column reads "unknown" (never 0), `late` is computed with the likely set when exactly one is likely and is null with the text "rule set not chosen" otherwise, and the row names the advisory verdict `insufficient_data`

### REF-07-AC6: isolation, replay and pack off
- **Given** Alpha rows, a Bravo administrator, and the pack off at Plant 2
- **When** Bravo reads the list and the tile, Dana reads the list for Plant 2, and the quick create is replayed five times with one client id
- **Then** Bravo sees none of Alpha's rows (empty list, tile 0); Dana gets 404 for the Plant 2 filter (pack off); the five replays give one asset and one `missing_field` item; negative controls NC1 (Dana reads Plant 1, 200) and NC2 (a Bravo user reads Bravo's own list, 200)

## Deferred

The data-quality items for additions with no cylinder, unreconciled cylinders, late entries and contractor documentation overdue are R7 (REF-68, derived source `pack_data_quality`); the "installed after the date" rule for the 82 set needs a content date that was not read.
