---
id: FLT-30
title: "Vehicle hold until certified, no override, visible to the driver"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-30 (F4-D); grounding G2 (FLT-30); FG3 (stale: built as PEN-37, PEN-53); section 6 disagreement 2"
tag: PARTIAL
decisions: ["FLD1", "Addendum FL10", "Addendum FL12", "Addendum FL26", "PEN-37", "PEN-53", "PEN-28", "PD4"]
owner-overlap: "FLT-27, FLT-28, FLT-31, FLT-34, FLT-60 (R5), PEN-37 (holds), PEN-53 (hold cache), WOM-47, D4a, FLT-17 (disposal guard, R1)"
screens: ["Hold banner on vehicle start and scan page (existing screens, additive text)", "Held vehicles list (existing pack record list pattern)"]
components: []
---

# FLT-30 - Vehicle hold until certified

## Requirement

**Vehicle hold until certified.** When a DVIR lists a defect, the vehicle shows **Held: defect awaiting certification** until every defect on the report has a certification (FLT-28). The hold appears on the vehicle, on the QR landing page and in the driver's next DVIR screen; a new "no defects" report cannot be submitted for a held vehicle; the hold can be lifted only by the certification record, with **no override**. The hold is a vehicle state separate from out of service for downtime purposes (a hold that is certified "repair unnecessary" in minutes is not downtime). Online it fails closed (PD4). The product cannot stop a truck physically; it makes the state visible and the record honest. **CORE GAP FG3** (WOM-47 makes every out-of-service status create a downtime record and needs a return-to-service sign-off; a hold needs a lighter state). **Acceptance:** Given vehicle V has a DVIR with an uncertified defect, when a driver scans V and submits "no defects", then the submit is refused and the hold banner is shown.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(3)(i), (ii) ("before the vehicle is operated again"); 396.9(c)(2) for the official order case; CORE WOM-47, D4a, PD4; SME:TB, RT

Open question (F4 file): Marcus fears false holds for trivial items; see section 6, item 2

## Grounding

Tag: PARTIAL. REUSE: hold state, visibility on asset, location, scan and offline cache, not-downtime default, clear only by certification (PEN-37, PEN-53). NET-NEW: automatic hold per defect from a check, refusal of a no-defect report on a held vehicle, no-override by data, who-to-call text, one-step clear.

- Hold table `app.hold` M099:406-440 (`state active|restored_awaiting_signoff|cleared`, `counts_as_downtime` default false, `source` incl. `request` and `defect_report`, `source_ref_id`, `clear_certification_id`); frozen when cleared (`tg_hold_frozen` M099:~455); several open holds per asset allowed (`ix_hold_target` is not unique).
- Never touches status or downtime: `Holds.cs:11-14`; downtime only when marked (`AssetService.Detail.cs:58`).
- Shown on asset detail with `needsCertification` (`AssetService.Detail.cs:106`), location detail (`LocationService.cs:113-118`), scan (`LabelService.cs:226-229`), hold-status and offline `as_of` (`R7Endpoints.cs:78-88`).
- Placing needs `assets.edit` (`Holds.cs:50`); clearing needs `assets.approve` (`Holds.cs:170`); source check includes `defect_report` (`Holds.cs:47`).
- Pre-use does not look at holds (no `hold` in `InspectionService.cs`); no create path refuses on a hold.
- Fail closed offline: PD4 pattern, staleness setting `offline.status_staleness_minutes` (`HoldStatusSettingsService`).

Findings:
- F4-FLT-30-a: "FG3: no light hold state": it exists (Run 9 R5, PEN-37).
- F4-FLT-30-b: "lifted only by the certification record": the built clear is two calls, restore (`assets.edit`) then clear (`assets.approve`) with a certification id (`Holds.cs:132,166`); both verbs are Administrator only by default; a rule with `allow_override: false` removes the override. FL12 adds clear-on-certification (FLT-28).
- F4-FLT-30-c: "a new no-defects report cannot be submitted for a held vehicle": not enforced for any report type; net-new create guard.
- F4-FLT-30-d: "the banner must say who to call" (F4 section 6): `ScanHoldView(Id, State, ReasonLabel, ReasonNote, StartedAt)` has no contact (`LabelContracts.cs:74`).

## Design

- Placement: `FleetDvirTypeRules.CreatedAsync` places one hold per defect through a new internal generic entry `IHoldPlacement.PlaceByCheckAsync` (mirror of `IOutOfServiceService.SetByCheckAsync`; needs no `assets.edit`; person actor only; callable only by services that register for it), reason `dvir_defect` (config list `hold reason`, pack data), source `defect_report`, `source_ref_id` = the defect entry id, `counts_as_downtime` false. Hold `started_at` is the server time. One report with three defects makes three holds; the vehicle is "Held" while any hold is active (derived).
- Create guard (additive, from layout data `refuse_when_hold`): a report with no defect entries (check kind `no_defect`) for an asset with an active or restored-awaiting-signoff hold is refused 409 `fleet_dvir_vehicle_held` with the hold list and the who-to-call text. A defect report on a held vehicle is allowed (more holds). A late report whose occurred-at is before the vehicle's next use is still placed as open (FLT-26).
- Who to call: site setting `fleet.dvir.hold_contact_text` (up to 200 characters, approved path of FLT-25); `ScanHoldView` gets an optional `ContactText` read through the hold reason's data key `contact_setting_key` (no pack id in core); shown on the scan page, the start screen and the refusal body.
- Visibility: reuse asset detail, scan, location detail, `/assets/{id}/hold-status` (PEN-53, offline cache, staleness limit). Online it fails closed: if the hold status cannot be read, `POST /fleet/dvir` with `no_defect` is refused 503 `fleet_dvir_hold_unverified` (never accepted unverified). The offline queue and staleness text are R5 (FLT-60).
- Lift only by certification: no override (`allow_override: false`); the restore route on a `defect_report` hold writes `restored_awaiting_signoff` only and clearing still needs the certification (clear_on_certification of FLT-28 composes both). Hold never writes `asset_status_event` (never downtime). "Repair unnecessary" rate is tracked by FLT-29 (answers disagreement 2).
- Disposal and switch-off: FLT-17 (R1) registers an `IDisposalGuard` over open DVIR holds; PEN-52 already blocks a pack switch-off with open holds. Pack content version is stamped on each hold (FL26): the hold row carries `pack_version` and a content update never changes an open hold.
- Audit (same transaction): existing `assets.hold.placed`, `assets.hold.cleared`; `fleet.dvir.reported` lists hold ids. RS: audit, roles (internal entry), signatures (clear by certification only).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the product cannot stop a truck; it makes the state visible and the record honest, and the banner says who to call [INF].
- Marcus Delacroix [SME]: a hold on every defect is right only if "repair unnecessary" is quick and its rate is visible (FLT-29) [INF].

## Acceptance

### FLT-30-AC1: no-defect report is refused on a held vehicle (source acceptance)
- **Given** T-114 with active hold H-1 from a defect reported on 2027-03-08, contact text "Shop lead Sofia Lindqvist, ext 214", driver Amara Okafor
- **When** on 2027-03-09 at 05:50 America/Chicago Amara scans T-114 and posts a no-defect report
- **Then** the answer is 409 `fleet_dvir_vehicle_held` with the banner "Held: defect awaiting certification", the hold reason and the contact text, and no report row is written

### FLT-30-AC2: automatic hold per defect, not downtime
- **Given** T-114 in service with no hold
- **When** Jamal Reyes signs a report with two defects on 2027-03-08
- **Then** two `app.hold` rows exist (state active, source `defect_report`, `source_ref_id` the defect entries, `counts_as_downtime` false), the asset status is unchanged, no downtime record is written, and `assets.hold.placed` is audited twice in the same transaction

### FLT-30-AC3: lifted only by certification, no override (negative)
- **Given** hold H-1 active on a horn defect (group not review first, so one certification suffices)
- **When** administrator Harriet Boyd calls restore then clear with no certification, and with an override flag
- **Then** the clear is refused 409 `hold_clearance_certification_required`, the override is refused, the hold stays; after Sofia's `repair_unnecessary` certification with a reason the hold clears and no downtime was recorded

### FLT-30-AC4: visible on QR, start screen and offline cache
- **Given** the active hold H-1
- **When** a driver scans T-114, calls `GET /fleet/dvir/start/{id}` and `GET /assets/{id}/hold-status`
- **Then** all three show the hold with reason, start time and contact text; the cache answer carries `asOf` and the staleness setting, and an unreadable status refuses a no-defect post 503 `fleet_dvir_hold_unverified`

### FLT-30-AC5: isolation with negative control
- **Given** Alpha's hold H-1 and a Bravo user, and an Alpha user at Depot South only
- **When** each calls `GET /assets/{T-114}/hold-status` and the scan resolve
- **Then** both get 404 and no hold data; negative control NC1 (Alpha driver at Depot North sees the hold) and NC2 (a second hold on another Alpha vehicle at Depot North is listed separately)

### FLT-30-AC6: concurrent reports
- **Given** two drivers reporting defects on T-114 within the same second
- **When** both post
- **Then** both reports and their holds are stored (several open holds allowed), the vehicle shows "Held" with the combined count, and each report is idempotent by its operation id

## Deferred

- Offline hold cache behaviour on the device (client half) and the staleness limit value: FLT-60 server half is R5; the client half and real-device behaviour are owed human checks; the staleness value is practitioner owed (FL24).
