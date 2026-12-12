---
id: WOM-12
title: "Work order covers several assets, with per-asset tasks, outcomes, failures and downtime"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-12; cmms-business-requirements.md line 58; Architecture Addendum v1 D1 (work_order_asset line table from R1); round R5"
parent: "WOM-02 (a work order has one or more assets). Row: 'A work order can cover several assets, with tasks, outcomes, failures and downtime recorded per asset.'"
decisions: ["D1", "D14", "Q13"]
owner-overlap: "WOM-02 owns the header and the asset lines; WOM-12 owns the per-asset outcome fields; WOM-19 and WOM-20 consume the per-asset line as the unit of downtime and failure"
screens: ["scr-wom-detail", "scr-wom-execute", "scr-wom-add"]
components: []
---

# WOM-12 - Work order covers several assets

## Requirement

Source row text (grounding_B1.md, WOM-12): "A work order can cover several assets, with tasks, outcomes, failures and downtime recorded per asset." Priority Should, phase 1a-S, source cmms-business-requirements.md line 58, evidence CMP 2/4; SME:AR; decision Q13 (rounds; per-asset failures and downtime); no D-number.

Plain meaning: the per-asset line (`work_order_asset`, one row per asset on the order, created in R1 so no migration is needed here) is the unit that holds the task (a per-asset unit of work, UI word: task), the outcome, the failure data and the downtime. The order header holds no failure code and no downtime of its own. The screens are scr-wom-add (choose the assets), scr-wom-detail (per-asset tabs or rows) and scr-wom-execute (technician completes each asset task). Permission area: work_orders (view, create, edit).

Reuse status: the asset master and the `work_order_asset` line table are REUSE of R1 work (Addendum D1). The per-asset outcome fields (task status, outcome, failure link, downtime link) are NET-NEW columns or a child table; no code path exists today (grounding_A section 1: no work order code on disk, found by work.?order, WorkOrder). Downtime is not stored here: it is an `asset_status_event` row with source work_order (REUSE `Modules.Assets/AssetService.Status.cs`, see WOM-19).

Decision: an 'all pass' group action marks every task on the order passed in one step and records the same actor and time per asset line (no five full closeouts for a clean round). Decision: a failure or downtime entered on one asset line never attaches to the header or to a sibling line.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: with one downtime and one failure code per order, MTBF per asset is wrong; the per-asset line must be the unit of failure and downtime [V grounding_B1 WOM-12].
- Rosalie Thibodeaux [SME]: do not make her complete five full closeouts for a clean round; allow 'all pass' on the group [V grounding_B1].
- Walter Fontaine [SME]: a retired asset must not be added to a new order (LDM rule: new orders refused for a retired asset) [V grounding_A section 1].
- Marcus Delacroix [INF]: removing an asset line after work started must be a logged change, never a silent drop.
- Site scope [INF]: all assets on one order must be inside sites the editor can access; an asset outside answers 404.

## Acceptance

### WOM-12-AC1: Round of five assets

- **Given** a planner on scr-wom-add with five assets selected and a technician working on scr-wom-execute
- **When** the technician records a task outcome on each asset line and closes out
- **Then** five task rows and five outcomes exist, each linked to its asset line, and the header shows a roll-up count (for example 5 of 5 done)

### WOM-12-AC2: Failure stays on one asset

- **Given** a corrective order with five asset lines, one of which failed
- **When** failure data is recorded on that line
- **Then** it attaches to that asset line only, the other four lines have no failure record, and one audit event workorders.workorderasset.outcome_recorded names the asset line

### WOM-12-AC3: Downtime per asset, not summed (SME edge)

- **Given** downtime on two of the five assets
- **When** the order is viewed and the asset timeline of each is opened
- **Then** each asset shows its own interval (an `asset_status_event` with source work_order), the order shows both intervals listed per asset, and no combined total is stored on the header

### WOM-12-AC4: All pass on a clean round (phone, 320 px)

- **Given** a technician on a 320 px screen with a five-asset round and no findings
- **When** they use 'All pass' and confirm
- **Then** every line is marked passed with the same actor and time, the action needs a deliberate confirm tap, no page scrolls sideways, and one audit event per line is written

### WOM-12-AC5: Permission and tenant isolation (negative)

- **Given** a user without work_orders.edit and a user of organization B
- **When** each tries to add or change an asset line, or to read the order by id
- **Then** the first is refused (403, controls disabled with reason), organization B gets 404 with no hint, and an asset of another site outside the editor's scope is refused with 404

## Out of scope here

Per-asset checklists templates beyond the step copy (WOM-13), failure code lists (WOM-20), downtime reason lists (WOM-19), cost split per asset (not required by the row).

## Open questions

- Whether the roll-up percentage shown on the header counts 'all pass' lines as done; lean: yes.

## Test notes

backend: per-asset line outcome rules, retired asset refusal. api: 403, 404 across organizations and sites. isolation: `work_order_asset` isolation class with negative control. e2e (@phone): all pass at 320 px.
