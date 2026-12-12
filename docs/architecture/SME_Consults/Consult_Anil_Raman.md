# Consult: Anil Raman (AI reliability/asset-data lens) - S1 asset and location domain model

> **Run 19 pointer (2026-12-10):** advice record from Run 1, kept as written. Re-read in Run 19: the advice largely matches what was built; no change. Current set: [README](../README.md).

AI persona, not a credentialed reviewer; all positions [SME] unless tagged. Read: persona, SME prompt, Module C (AST-01..30, DC1-DC6), elicitation 04, decision register (D10 keep-by-default, DB5 no live sensor triggers), Run1 scope sections 2 and 6. Not read: WOM-47 and PMS-20 text (not in files I was given), so those hooks are [INF].

Verdict: Approve with changes.

## 1. Entities
Real domain objects:
- **Site** and **location node** (one self-referencing location table; site = root node type with address, coordinates, time zone, contact). Node type is a licensee-configurable label list (site, building, floor/area, room), not hard-coded tables. Depth unlimited in schema; soft warning above ~8.
- **Asset** (own parent_asset_id, required location_id), **asset class** (empty library, DC4), **criticality scale** (per-org list of levels, each with consequence text; asset stores level id, not the letter), safety-critical boolean, pack flags (a small flag-code table or jsonb keyed by registered flag codes; not columns).
- **Meter** (per asset: name, unit, kind cumulative vs gauge) and **Meter reading** (append-only). **Document** + **Document revision**. **Warranty** (many per asset). **Asset status event** (history). **Transfer** (request, approval, reason, from/to). **Downtime cost rate** (on asset, falls back to class).
- **BOM link**: a placeholder table asset_part_link(asset_or_model, part_id uuid, qty) with part_id NOT FK-enforced until S4, or defer the table and ship only the extension point. I prefer deferring; AST-20 shows "none yet" until S4. [SME]
Incidental / not tables: **timeline** (a query/view over event sources, not a stored table); cost of ownership (computed); roll-ups (computed); QR label (generated from system id).

## 2. Keys
- Permanent id: UUIDv7, never editable, printed in QR as a short opaque code or URL containing it. Tag: editable text, unique **per org among non-retired assets** (case-insensitive, trimmed); allow reuse of a tag only after the holder is retired, and keep tag history (old tags stay searchable so a scan of an old nameplate still resolves).
- Serial: not unique by constraint (vendors reuse, blanks, "N/A"). Warn on same manufacturer + serial; block only with explicit override and reason. Normalize ("N/A", "none", "unknown", "0" = blank).
- Name duplicate: warn on normalized-equal or trigram-similar name in same location + class (AST-06); never hard-block. Warnings are data, logged as data-quality items.

## 3. Hierarchy (PostgreSQL 18)
Choose **adjacency list (parent_id) as source of truth plus a maintained closure table** (ancestor, descendant, depth, org_id) for each tree. Reasons: roll-ups (AST-03) become one indexed join; ltree path labels break on move/rename and need re-writing whole subtrees with contested label rules; recursive CTE alone is fine for editing but slow for dashboards. Closure rows are written in the same transaction as the parent change. Cycle prevention: on set-parent, reject if new parent is in the closure descendants of the node (one query), plus a deferred constraint test that closure has no (x,x) row with depth>0. Move subtree: one transaction, delete closure rows linking the subtree to old ancestors, insert cross-product for new ancestors; lock the subtree root `FOR UPDATE`; write one audit/timeline event on the root, not per descendant. Moving a location does **not** rewrite history: work orders keep the location id they were created with, and the asset timeline records "location at the time" (store location_id on events). Rule between trees: an asset's parent asset need not be in the same location (a component can be in the pump's room), but warn when it differs. Moving a parent asset to another location: ask whether children follow (default yes, explicit choice).
Roll-up reports must say which hierarchy snapshot they use: current tree (default) vs as-of event. [SME]

## 4. Meters
- Fields: unit from a controlled list (hours, miles, km, cycles, gallons, psi, degF ...) plus numeric value as numeric(18,4), never text (persona regulation grounding). Unit is fixed on the meter; changing it requires a new meter (or a conversion record).
- Reading: value, **observed_at** (device/source time, tz-aware), **received_at** (server time), source (manual, api, csv, scan), source_ref (idempotency key), entered_by. Reliability metrics use observed_at; sequence and audit use received_at. Keep both, always.
- Duplicates: unique (meter_id, observed_at, source_ref) -> idempotent re-post returns existing. Same observed_at with different value = conflict, store both, flag.
- Out of order: accept and insert by observed_at; "current value" is the latest observed_at, not latest received. Reject observed_at in the future beyond a skew tolerance (e.g. 5 min) -> flag, do not silently clamp.
- Cumulative meters: a reading lower than the previous = rollover, replacement or typo. Do not auto-accept: flag "decrease", require reason (rollover, meter replaced, correction). Meter replacement = new meter epoch (offset), so total life = sum of epochs. Corrections are new rows that supersede, never edits of the original.
- Plausibility: optional min/max and max-rate per meter, warn only (DB5: no live triggers).

## 5. Status
Statuses per AST-15; transitions stored as events (from, to, reason code, reason text, actor, effective_at, recorded_at). Out of service requires a reason from a configurable list (WOM-47 hook): the OOS event carries start; the return-to-service event carries end; downtime is derived from the pair, not typed again [V persona regulation grounding; 1910.178(q)(1), 396.11(a)(3) cited there, not re-read]. Effective_at can be back-dated (with reason, audited); recorded_at cannot. Open OOS intervals are legal; a second OOS while OOS is a reason change, not a new interval.
Retire: status "retired" with date and reason; suspends PMs and refuses new work orders (except an admin override "closeout/backfill"); all records remain (D10, default keep). Retired vs disposed: disposed adds disposal date/method/value. Reactivation allowed from retired (event), not from disposed. Retire a parent with active children: block unless children are retired or reparented in the same action. Tag released only on retire.

## 6. CSV import framework
- Staged: upload -> parse into a staging table with row number and raw values -> validate -> dry run report -> commit as a named batch. Dry run executes the **same code** as commit in a rolled-back transaction, so it cannot disagree.
- All-or-nothing by default per batch; optional "import valid rows, skip errors" mode, with the error file downloadable as the same CSV plus an error column so it can be fixed and re-uploaded.
- Order: classes, then locations (parents before children, resolved by a path or external key, cycles reported), then assets (parent asset by external key, within the file or existing), then meters.
- Idempotency: every row carries an external_key (user's own id); re-import updates by (org, external_key) or reports "unchanged", never duplicates. Default is create-only unless the "update" mode is chosen; update mode lists field diffs in the dry run. File hash recorded so the same file twice warns.
- Validation: encoding (UTF-8 with BOM), delimiter, header match, required columns, class exists or "create class" flagged, tag and serial duplicates vs DB and vs the file, limits (rows, size). Unknown columns ignored with a warning.
- Rollback: a committed batch can be undone if nothing created by it was since edited or used (any work order => no undo); otherwise retire. Every created row carries import_batch_id. Audit: one batch event plus rows.
- Readings via CSV/API (PLT-34): same staging, idempotent via source_ref, partial-success response lists per-row accepted/duplicate/rejected.

## 7. Timeline
Query, not table. S1 sources that can exist: asset status events, transfers, location moves, meter readings (collapse high-volume into daily aggregates in view), document add/revision, warranty add/expire, import creation, tag/class/criticality changes. Work orders, inspections, downtime, parts, certifications arrive S2+.
Hook contract: each module registers a **timeline source** (a read view/function) returning: event_id, org_id, asset_id, event_type (namespaced, e.g. wo.closed), occurred_at (when it happened in the world), recorded_at, actor_id, summary (short text), detail_ref (module + id for drill-through), location_id_at_time, severity/category, visibility permission. Rules: events are append-only and immutable; occurred_at is mandatory; the module owns the data, the timeline never copies it; the timeline filters by user's site/role (AST-26). Prefer registered views over a publish/subscribe copy table, so no sync failures. Ordering by occurred_at, ties by recorded_at.

## 8. Top 10 data-quality scenarios
1. Two assets, same serial, different locations (swap or duplicate?).
2. "Misc Equipment" catch-all created by non-admin or via CSV.
3. Tag reused after retire; old nameplate scanned.
4. Move a building with 400 assets while a work order is open on one.
5. Parent cycle via CSV (A parent B, B parent A).
6. Meter reading lower than previous (rollover vs typo vs replacement).
7. Device reading arrives 3 days late, out of order, then re-posted.
8. Asset set OOS with no return; later retired while OOS.
9. Import of the same file twice; half the rows edited in between.
10. Criticality scale edited (C removed) while assets use it; class deleted while in use (block; retire class).

Given/When/Then:
- **AST-01** G a site with no time zone / When saved / Then rejected with field error. G a room under a floor under a building / When the building is moved to another site / Then descendants' paths update, history keeps the old location, one audit entry exists. G move target is a descendant / Then refused.
- **AST-02** G asset A parent of B / When B is set as A's parent / Then refused (cycle). G a parent asset in a different location / When saved / Then allowed with a warning. G an asset with no location / Then rejected.
- **AST-05** G tag "P-101" on an active asset / When another asset is given "p-101 " / Then rejected (normalized). G the tag is changed / Then system id unchanged, old tag still finds the asset, change is in history. G a serial already exists / Then warning, save allowed with acknowledgement.
- **AST-08** G a CSV with 3 bad rows of 100 / When dry run / Then zero rows written, report lists 3 row numbers with reasons. G the same file committed twice / Then second commit creates 0 rows and reports 100 unchanged. G a cycle in parent keys / Then those rows error, others per chosen mode.
- **AST-15** G asset in service / When set OOS without reason / Then rejected. G OOS from 08:00 to 14:30 / Then derived downtime is 6.5 h from effective times. G back-dated effective_at / Then allowed only with reason, recorded_at is server time.
- **AST-16** G retired asset / When user tries delete / Then not available (no API route); When PM due / Then none generated; When a record inside retention / Then still readable. G retire parent with active child / Then blocked.
- **AST-22** G meter at 1200 h / When 1100 h arrives / Then flagged "decrease", not accepted as current until reason given. G the same reading posted twice with same source_ref / Then one row, second returns the first. G observed_at older than latest / Then inserted in order, current value unchanged. G future observed_at by 1 day / Then rejected.

## 9. Expected disagreements with Rosalie Thibodeaux (field technician)
- Anil wants class-scoped required fields, reasons on OOS/decrease readings, and tag/serial warnings; Rosalie will say each extra prompt costs taps with gloves and no signal. Resolution proposal: reasons are one-tap picklists, warnings never block in the field, strict checks live in admin/import. [SME]
- Rosalie wants scan-first and fast reading entry; Anil wants units, plausibility checks and observed time. Default unit and a numeric keypad; time defaults to "now".
- Deep hierarchies: Anil wants component-level assets for failure data; Rosalie wants browsing by location and few levels. Keep depth optional and the browser location-first (DC1).
- Back-dating OOS: Rosalie records after the fact; Anil requires effective_at plus audit, accepting it.
