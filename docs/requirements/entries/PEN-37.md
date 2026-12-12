---
id: PEN-37
title: "Light hold and location impairment"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R5"
status: Resolved
source: "K file row PEN-37; CG-30; F4 FG3, F6 HG4; FLT-30, 42, 48; HCF-19, 26; grounding K5 PEN-37 (SAF-37a, 37b, 37c)"
tag: NET-NEW
decisions: ["PK6", "Addendum D17", "D12", "D26", "D27", "D28"]
owner-overlap: "WOM-47 (out of service keeps its meaning, AM-06), PEN-28 (certification, R3), PEN-40 (location target, R4), PEN-53 (offline cache, R7), PEN-31 (operator sees hold status, R4), PEN-34 (a permit may place a hold)"
screens: ["Holds panel on asset detail, location detail and the QR landing page (existing panel pattern)", "Holds list with a Restored awaiting sign-off filter (existing list pattern)"]
components: []
---

# PEN-37 - Light hold and location impairment

## Requirement

Full source text: "**Light hold and location impairment.** A **hold** record can be placed on an asset or on a **location or portion of a building**: start, reason, source, who, optional end, and a clear step with sign-off (PEN-28 when the pack says so). A hold is **not downtime** unless marked, and does not touch the out-of-service status (WOM-47). A hold shows on the asset, the location and the QR landing page. A state \"restored, awaiting sign-off\" is reportable. **Acceptance:** a held vehicle shows no downtime; a certified hold clears in one step"

## Grounding

Tag: NET-NEW. REUSE only as shape: the QR landing `GET /scan/resolve`, the asset detail view, the M038 table recipe, the return-to-service sign-off precedent. Nothing in code is a hold: "hold" hits are work order on_hold, project hold and retention legal hold.

Evidence (K5):
- `asset.status CHECK IN ('in_service','out_of_service','standby','retired','disposed')` (M008 generated:114); downtime is derived, not stored: `AssetService.DeriveDowntime` (AssetService.Status.cs:323) reads `app.asset_status_event`; the open episode is read from the same table (`OutOfServiceEpisodes.cs:8-10`, "no second table").
- Return-to-service sign-off `POST /work-orders/{id}/return-to-service` (CloseoutEndpoints.cs:35-36, `Actions.Verify`); gate `EnsureNoOpenEpisodeAsync` (AssetService.Status.cs ~:48).
- QR landing `LabelEndpoints.cs:44`; asset detail `AssetService.Detail.cs`.
- `app.location_node` has no status beyond node status (SAF-37c); `app.stock_location` is not a location node.

SAF findings for this row:
- SAF-37a: AM-06 text "out of service keeps its current meaning" is accurate. "Downtime record" is not a stored record (derived intervals plus the M039 `asset_status_event.source` column). A hold "not downtime unless marked" must therefore never write an `asset_status_event` row.
- SAF-37b: K cites PEN-28 for the certified clear; PEN-28 is in R3 of this run (PEN-19 to 28), so it exists in the K set and is built before R5. If R3 slips, the certified clear is blocked, not the hold.
- SAF-37c: there is no portion-of-building concept; a portion is modelled as a child `location_node`.

## Design

New migration (number assigned at build); no applied migration is edited.
- New `app.hold` (composite PK org_id,id; UUIDv7; FORCE RLS; no DELETE grant; recipe of M038 including `tg_reject_delete`, immutable keys, bump version): `target_kind` asset|location_node, `target_id` (FK pair to the target table through a check trigger, each FK carries org_id), `started_at timestamptz`, `reason_value_id` (config list "hold reason", admin defined), `reason_note`, `source` (manual|inspection|driver_report|work_order|permit), `source_ref_id` nullable, `placed_by`, `expected_end_on date` nullable, `state` active|restored_awaiting_signoff|cleared, `restored_at/by`, `cleared_at/by`, `clear_certification_id` nullable (R3 certification), `clear_signature_id` nullable (R3 record signature), `override_reason` nullable, `counts_as_downtime boolean NOT NULL DEFAULT false`. A trigger freezes a cleared row (WW001). Hold never writes `app.asset_status_event` and never changes `app.asset.status` (structural test: no reference from the hold service to the status writer).
- Downtime when marked (D17): `counts_as_downtime` is set at placement or by an audited update before clearing. `DeriveDowntime` reads marked holds as an extra read-side interval of source hold and merges overlap with any out-of-service interval, so one interval is counted once (WOM-19 single downtime record rule). No stored downtime row is created.
- Clear step: `POST /holds/{id}/restore` marks the target physically restored. If a `status_clearance_rule` (R3, D12) says holds of this reason clear only with a certification, the hold moves to restored_awaiting_signoff and `POST /holds/{id}/clear` needs an R3 certification with outcome certified for this hold; with it present the clear is one call. With no rule, restore and clear happen in the one step. A rule that allows override (default none) permits clear with `override_reason` and a supervisor notice, audited as `assets.hold.cleared_with_override`.
- Visibility: holds are listed in `AssetService.Detail`, on location detail, and in `GET /scan/resolve` as `holds[]` (additive field). Location views read through `IHoldReader` in `Assets.Contracts` (module boundary rule). Responses carry `as_of` for the PEN-53 cache (limit owned by PEN-53, R7). An operator role sees hold status only, as PEN-31 (R4) defines.
- Report: `GET /holds?state=restored_awaiting_signoff&site=...` lists restored-awaiting rows with age (existing list pattern, area Assets View).
- Endpoints: `POST /holds` (asset target `Areas.Assets, Actions.Edit`; location target `Areas.Locations, Actions.Edit`, constant confirmed at build), `PUT /holds/{id}` (Edit), `POST /holds/{id}/restore` (Edit), `POST /holds/{id}/clear` (`Actions.Verify`), `GET /holds`, `GET /holds/{id}` (View). Errors: `hold_target_not_found` 404, `hold_clearance_certification_required` 409, `hold_already_cleared` 409.
- Audit: `assets.hold.placed`, `assets.hold.updated`, `assets.hold.restored`, `assets.hold.cleared`, `assets.hold.cleared_with_override`, `assets.hold.downtime_marked`.
- Retention: record type `hold` (table `app.hold`, event closed at clear, purge false). RS: retention, audit, signatures, isolation.
- Screens: a Holds panel and a list with one filter; no novel design.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a vehicle with an open defect must not roll until someone certifies the repair, and the hold must not pollute the downtime numbers [INF].
- Walter Fontaine [SME]: a restored area awaiting sign-off is exactly the state an auditor asks about; it must be one filter away [INF].

## Acceptance

### PEN-37-AC1: a held vehicle shows no downtime
- **Given** vehicle TRK-204 in service with 0 downtime hours for December 2026, and a hold placed 2026-12-04 08:15 America/Chicago for "Brake defect, certify before use"
- **When** the downtime report runs for 2026-12-01 to 2026-12-31 and the asset status is read
- **Then** downtime is still 0, status is in service, no `asset_status_event` row was written, and the hold shows on asset detail, its location and the QR landing

### PEN-37-AC2: a certified hold clears in one step
- **Given** a clearance rule for reason "Brake defect" and an R3 certification with outcome certified for this hold
- **When** the inspector calls clear on 2026-12-05 09:40
- **Then** the hold is cleared in that one call with the certification id stored, and `assets.hold.cleared` is written in the same transaction

### PEN-37-AC3: clear refused without the certification (negative)
- **Given** the same rule and no certification, then a certification with outcome not certified
- **When** clear is called each time
- **Then** each is refused 409 `hold_clearance_certification_required`, the hold stays restored_awaiting_signoff, and with an override rule off the supervisor override is also refused

### PEN-37-AC4: restored, awaiting sign-off is reportable
- **Given** three holds: active, restored awaiting sign-off since 2026-12-05 07:00, cleared
- **When** `GET /holds?state=restored_awaiting_signoff` runs
- **Then** only the middle hold is listed with its age, and counts and filters never include holds of another organization or an out-of-site user

### PEN-37-AC5: marked downtime counted once
- **Given** a hold marked as downtime from 2026-12-06 08:00 to 12:00 and an overlapping out-of-service interval 10:00 to 14:00 on the same asset
- **When** downtime is derived
- **Then** the total is 6 hours (08:00 to 14:00), not 8, no stored downtime record exists beside the derived one, and `assets.hold.downtime_marked` was written when it was marked

### PEN-37-AC6: location or portion of a building
- **Given** location "Warehouse B, east bay" (child of "Warehouse B")
- **When** a hold "Sprinkler impairment" is placed on the east bay
- **Then** it shows on the east bay and on the parent location view as a child hold, and not on assets that happen to sit in that bay

### PEN-37-AC7: tenant isolation with negative control
- **Given** organization A's hold id and an out-of-site user of A for a hold at another site
- **When** an organization B user and the out-of-site user request the id and the QR landing for that asset
- **Then** both get 404 and see no hold; NC1 and NC2 pass for `app.hold` in `INT/Run9`

### PEN-37-AC8: double click is idempotent
- **Given** a restored-awaiting hold and two clear calls at the same moment
- **When** both run
- **Then** one succeeds, the other gets 409 `hold_already_cleared`, and exactly one `assets.hold.cleared` row exists

## Deferred

The device cache and "status unverified" display wait for Run 8 (D26); PEN-53 (R7) owns the staleness limit. This entry delivers the server contract field `as_of`.

## Resolution (Run 9 R5)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests b045fa0 (QA, before the code) and the QA fix 3b5867e; code a40422a (checkpoint), bb28c22 (M099 and the R5 backend), 40fe4c2 (screens), a34b9c5 (disclosed amendments K690, K691).
- Suites: unit 2211/2211; structural Run9RoundR5 91/101 red -> 101/101, regression slices 227/228 then 118/118 after the openapi regeneration; integration R5 119/119 red -> 119/119 (isolation 60/60 after the QA fix), Permit|StartGate|Checklist 215/216 (the same test), Document|Asset 269/269, Location|Timeline 86/86, Reminder|Notification 50/50, Report|Kpi|Compliance 155/155, Isolation 1465/1466 then K690 (23/23), Run9.R3|R4|R4Fix|R5 341/341; frontend R5 specs 20 red -> 20/20, full 1999/1999; ng build initial 599.00 kB of 600 kB; E2E run9-r5 first pass 3/3, then 3/3 twice, route sweep 2/2 (staff 104/112, operator 10/11, 0 errors), run9-r1..r4 + assets-r4 + locations-r4 18/18; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Permits, holds, documents and the mothballed status are RS for Scott (Gate 5: K532-K545, K667-K691). Several screens are API-only in R5 (finding R9-F19). The orchestrator closes after merge.
- This entry: KPI downtime does not yet count holds or mothballed (K684, for a ruling).
