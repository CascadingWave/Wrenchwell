---
id: PEN-17
title: "Effective-dated pack attributes and corrections"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R2"
status: Resolved
source: "K file row PEN-17 (K2, Must, Run 2); CG-13; F5 CG7, CG8, CG19; REF-05, 24, 32, 36; grounding K2.md PEN-17"
tag: PARTIAL
decisions: ["Addendum D21", "Addendum D2 and D3 (calculation registry, decimals as strings)", "Addendum D18 and D30 (protected attributes, no AI path)", "Addendum D28"]
owner-overlap: "PEN-06 (calculation registry and calc_run, R1), PEN-13 (addendum on a registered record), PEN-39 and PEN-40 (pack flags and location fields, R4), AST-01 and PLN-09 (site time zone, amended by AM-16), AST-13 (HVAC pack row, not core)"
screens: ["Asset detail, Attributes tab (history list, Changed on and Correct dialogs)"]
components: []
---

# PEN-17 - Effective-dated pack attributes and corrections

## Requirement

Full source text: "**Effective-dated pack attributes and corrections.** Pack attributes on assets (type, GWP, category, rule set, covered status) can be **effective-dated**, as full charge already is (AST-13). An edit is recorded as one of two kinds: **changed on this date**, or **was wrong from the start** (with a reason), which triggers a recompute of dependent calculations and clocks by addendum. A site's time zone is effective-dated too. **Acceptance:** a corrected full charge recomputes earlier leak rates and keeps the old results"

Row facts: priority Must; phase Run 2; source CG-13; F5 CG7, CG8, CG19; REF-05, 24, 32, 36; open question F5 Q12 (resolved by Addendum D21: the recompute runs through the calculation registry, new run by addendum, old run kept).

## Grounding

Tag: PARTIAL. REUSE: the site time zone history (built in Run 4), the effective-dating pattern of `downtime_cost_rate` and `clock_template_version`, the KPI `supersedes_id` "a recompute is a new row" pattern, the calculation registry of PEN-06 (R1) for the recompute. NET-NEW: a generic attribute definition and value history, the two edit kinds, the recompute job, `ZoneAt`, and an `edit_kind` on the time zone history.

- Time zone history built: `app.site_timezone_history` (M046 `M046_ClocksTimeZonesPermissions.sql` item 3): tz_id, previous_tz_id, effective_from instant, reason, changed_by, open_clock_count; append-only (`tg_a_site_timezone_history_frozen`), `uq_site_timezone_history_from`. Entity `Wrenchwell.Data/HandWritten/Run4Clocks.cs:96-118`; writer `Wrenchwell.Modules.Tenancy/SiteScheduleService.cs:92` `RecordZoneAsync`; event `SiteCalendarEvents.TimeZoneChanged` (line 85); record type `site_timezone_history` following `site` (`system-seed.json:198`).
- Pack flag on assets has no value or date: `app.asset_pack_flag` (M008 `M008_AssetCore.generated.sql:144`: asset_id, pack_flag_definition_id, note, cleared_at). Custom values: `app.custom_field_value` (M008:68), record_type CHECK `('asset','location_node')`, no history.
- Effective-dating precedents: `app.downtime_cost_rate` (M008, `uq_downtime_cost_rate` line 486), `app.clock_template_version` (M046).
- Recompute precedent: the KPI snapshot supersede (`Run6Reporting.cs:124`, "a recompute is a new row"; `ReportingEndpoints.cs:59` is a different recompute).
- Not found by "full_charge", "FullCharge", "GWP", "refrigerant" in `backend/src` except the pack row `hvac_refrigerant` (`system-seed.json:10`); not found by "wrong_from_start", "was_wrong".

SAF findings (all three): SAF-17a CG-13 and AM-16 are stale: the site time zone is already effective-dated (Run 4, M046, PLN-09); AM-16 is a documentation amendment. Only the "changed on this date versus was wrong from the start" distinction is not built (the history row has `reason` but no edit kind) and `ZoneAt` is not a function (no symbol found). SAF-17b "full charge is effective-dated already (AST-13)" is not true: AST-13 is a HVAC pack row marked Should with no entry file and no code; the effective-dated store for pack attributes is net-new and full charge is pack data (an attribute definition), not core code. SAF-17c `asset_pack_flag` holds only a flag with note and cleared_at; it cannot hold a type, GWP, category or rule set value.

## Design

- Tables (tenant pattern: composite PK, UUIDv7, FORCE RLS, no DELETE grant, `tg_bump_row_version`, `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys`; names per Addendum D21 and section 3):
  - `app.attribute_definition`: org_id, id, pack_code, code, subject_kind (asset, location_node), label, value_type (text, decimal, date, bool, choice), scale (decimal only), choices jsonb, protected boolean (AI and imports refused, D18, D30), effective_dated boolean. Filled from pack content when the pack is switched on (D1).
  - `app.attribute_value_history`: org_id, id, subject_kind, subject_id, attribute_code, value jsonb (decimals as strings with the declared scale, D3), effective_from date (site-local date of the asset's site), edit_kind (`changed` or `correction`), reason, supersedes_id (set on a correction: the row that was wrong), recompute_status (none, queued, done), recorded_by, recorded_at. Append-only (UPDATE refused except `recompute_status`). Unique (org_id, subject_kind, subject_id, attribute_code, effective_from) where edit_kind = changed; unique (org_id, supersedes_id). Triggers: a correction has the same effective_from as the row it supersedes and a reason of 10 or more characters; a changed row has no supersedes_id; the subject exists in the same organization (no cross-organization FK is possible on a polymorphic subject, so the trigger checks it).
- Value in force on a date: the changed row with the greatest `effective_from` on or before the date, then follow the correction chain to the latest correction. Service `AttributeValueService.ValueAtAsync(subject, code, date)` in the Assets module; the old rows stay readable.
- Two edit kinds: `changed` ("changed on this date"): new row effective from the given date, no recompute, earlier results untouched. `correction` ("was wrong from the start", reason required): new row superseding the wrong one; queues recompute.
- Recompute (Worker job kind `attribute.recompute` on the background job record): finds `calc_run` rows (PEN-06, R1) whose stored input list refers to the attribute value (subject, attribute code, as-of date on or after the corrected `effective_from`); for each it creates a NEW run with `supersedes_run_id` set and, when the run belongs to a closed pack record, adds a `pack_record_addendum` (kind `calc_recompute`, `calc_run_id`) so the old result stays visible beside the new one (stored results are never edited). Dependent clocks are not changed silently: each open dependent clock gets a correction request through the existing clock correction path for a person to approve (D5 conservative ruling, RS). Dependency to check at build: PEN-06 must store structured attribute references in the run input list; if R1 did not, a build fork (K500 and up) adds a nullable reference column.
- Site time zone: add `edit_kind text NOT NULL DEFAULT 'changed'` (changed, correction) to `app.site_timezone_history` (additive), with the same reason rule; a correction queues the same recompute for open clocks and schedules of that site. New service method `SiteScheduleService.ZoneAtAsync(siteId, instant)` (a query on the history) with a table test across a daylight-saving change. Audit: existing `SiteCalendarEvents.TimeZoneChanged` carries edit_kind; new `SiteCalendarEvents.TimeZoneCorrected` (`tenancy.sitetimezone.corrected`, same style as the existing name).
- Endpoints: `GET /assets/{id}/attributes?asOf=` (assets.view), `GET /assets/{id}/attributes/{code}/history` (assets.view), `POST /assets/{id}/attributes/{code}` (assets.edit; body value, effectiveFrom, editKind, reason; protected attributes refuse non-human actors with 403 `attribute_protected_actor`). Site route unchanged (`RecordZoneAsync`) with `editKind` added.
- Audit events (same transaction, constants in `AssetEvents`, catalog): `records.attribute.changed`, `records.attribute.corrected`, `records.attribute.recomputed` (one per recomputed run, with old and new run ids), and `tenancy.sitetimezone.corrected`.
- Retention record types: `attribute_value_history` (module assets, event created, purge false, follows nothing); `attribute_definition` is reference data (exemption row in `docs/audit/table-registration.md`, class reference data).
- Screens: an Attributes tab on the existing asset detail (list of values with effective dates and kind, a "Changed on" dialog and a "Correct (was wrong from the start)" dialog with reason).
- RS items: AI and import refusal (protected attributes), audit, retention.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: an auditor must see the value that was used on the day and the corrected value with the reason, side by side; a correction that overwrites is a finding.
- Anil Raman [SME]: "changed" and "was wrong" must be two different actions in the form, or people will pick the easy one and break the history.

## Acceptance

### PEN-17-AC1: a corrected full charge recomputes earlier leak rates and keeps the old results
- **Given** asset RTU-3 with attribute `full_charge` "25.00" (lb, scale 2) effective 2026-01-01, a closed pack record "LR-0012" holding the stored run (fixture calculation `test_leak_rate`, run on 2026-04-10) with inputs added "3.10" and full charge "25.00" and result "12.40" (percent)
- **When** an editor records a correction on 2026-05-02: full_charge "22.50", reason "Nameplate misread; photo attached", effective 2026-01-01
- **Then** the value on 2026-04-10 reads "22.50", the old row is still listed; the recompute job creates a new run with result "13.78" and `supersedes_run_id` pointing to the first run, whose result "12.40" is unchanged; "LR-0012" gains a `calc_recompute` addendum linking both runs; audit rows `records.attribute.corrected` and `records.attribute.recomputed` exist

### PEN-17-AC2: "changed on this date" does not recompute
- **Given** the history above
- **When** an editor records full_charge "30.00" as `changed`, effective 2026-09-01
- **Then** the value on 2026-08-31 is "22.50" and on 2026-09-01 is "30.00", no recompute job is queued, no new run exists, and `records.attribute.changed` is audited

### PEN-17-AC3: refusals (negative)
- **Given** the history above and a protected attribute `refrigerant_type`
- **When** a correction is sent without a reason, a second `changed` row is sent for effective date 2026-09-01, an import actor sets `refrigerant_type`, and a decimal "22.505" is sent for a scale 2 attribute
- **Then** the answers are 422 `reason_required` ("Say why the old value was wrong."), 409 `attribute_effective_date_taken`, 403 `attribute_protected_actor` ("This attribute can only be set by a person."), and 422 `value_invalid` ("full_charge allows 2 decimal places"); no row is stored for any of them

### PEN-17-AC4: site time zone, two kinds, `ZoneAt`
- **Given** site Plant 1 recorded as America/New_York from 2026-10-01 by mistake, with two open clocks
- **When** an administrator records a correction to America/Chicago with the reason "Entered the head office zone", effective 2026-10-01, and later a `changed` row to America/Denver effective 2027-03-01
- **Then** `ZoneAt(Plant 1, 2026-10-15T12:00Z)` is America/Chicago and `ZoneAt(Plant 1, 2027-03-02T12:00Z)` is America/Denver; the correction queues recompute and each of the two open clocks gets a correction request for approval, closed clocks and earlier results are untouched; the `changed` row queues nothing; `tenancy.sitetimezone.corrected` is audited

### PEN-17-AC5: tenant and site isolation with negative control
- **Given** Alpha's RTU-3 history, an administrator of organization Bravo, and an Alpha user whose sites exclude Plant 1
- **When** each calls `GET /assets/{id}/attributes/full_charge/history`
- **Then** both get 404 with the same body as an unknown id and see no row; the negative controls read the history as an Alpha user with Plant 1 (200 with 2 rows) and write one correction as the owner context

### PEN-17-AC6: concurrent corrections and audit in the same transaction
- **Given** two editors correcting the same row at the same moment
- **When** both commit
- **Then** one succeeds and the other gets 409 `attribute_already_corrected` (unique on `supersedes_id`); exactly one `records.attribute.corrected` row and one recompute job exist; with the audit writer forced to fail no row is stored

## Deferred

Recompute of dependent clocks that have no work order subject depends on the R1 clock subject change (D4); until then those clocks are listed for review but no correction request is created. Owner: R1 build, then this entry's job picks them up. AST-13 itself (full charge as an HVAC row) is pack content, not built in Run 9.

## Resolution (Run 9 R2)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 024c545 (QA, before the code) and e0b5d4c (attribute list); code 677f34a (M089-M094, pack records, record signature, levels, retention floor and anchors, attributes and zone corrections, pack transaction types), 63b70ef (test repairs at their cause, K579), e0b5d4c (screens), the close-out commit after it (attribute list, sweep link).
- Suites: unit 2211/2211; structural full 1213/1214 then the one red (route sweep link) fixed and 90/90 re-run; integration Run9 408/408, broad slice (retention, records, signatures, closeout, addenda, export, inventory, stock, site schedule, assets, isolation, identity, grants, provisioning) 2186/2187 (R9-F1 pre-existing, order-dependent); frontend unit 1842/1842; E2E run9-r2 4/4 three times (first pass 4/4 after the spec and attribute-list fixes), @phone pass, run9-r1 3/3, route sweep 2/2, chains records-r2, assets-r4, run5-r1 21/21; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- This entry: Import actor covered through a service-account key (no import path writes attributes); clocks without a work order are not recomputed by a zone correction (Deferred in the entry).
