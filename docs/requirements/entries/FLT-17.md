---
id: FLT-17
title: "Leaving the carrier's control: disposal date, pack reason, and the disposal guard list"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-17 (F4-B); grounding G1 (FLT-17); CORE AST-15, AST-16, AST-17, PMS-14"
tag: PARTIAL
decisions: ["FLD1", "FLD5", "FLD7", "Run 13 Addendum FL3", "Run 13 Addendum FL5", "Run 13 Addendum FL6", "Run 13 Addendum FL12", "PEN-37", "PEN-52 (pattern)"]
owner-overlap: "AST-15 (dispose), AST-16, AST-17 (transfer is not disposal), PMS-14 (decision on open clocks), PEN-37 (hold), FLT-21 and FLT-51 (retention anchor and file after disposal, R3 and R4), FLT-30 and FLT-48 (hold and out-of-service order records, R2 and R4), FLT-56, FLT-57"
screens: ["Asset detail dispose dialog (existing, pack reason list, blocker list, decision form)"]
components: ["AssetService.DisposeAsync", "IDisposalGuard (new, Assets.Contracts)", "asset disposal guards (hold, out-of-service, regulated clock)", "app.asset_disposal_decision (new)", "config_lists fleet_disposal_reasons"]
---

# FLT-17 - Leaving the carrier's control: disposal date, pack reason, and the disposal guard list

## Requirement

**Leaving the carrier's control.** Disposal (AST-15) of a fleet-class vehicle requires a **disposal date** and a reason from a pack list (sold, lease returned, transferred to another carrier or entity, scrapped, stolen or lost, other). The date is the retention anchor for the vehicle file (FLT-21). Before disposal completes, each open DVIR hold, each open out-of-service order and each open regulated clock needs a recorded decision (PMS-14, AST-16). Disposal never deletes anything. A vehicle moved between the licensee's own sites (AST-17) has not left control. **Acceptance:** Given a vehicle with an open DVIR defect awaiting certification, when disposal is attempted, then it is blocked until the defect is certified or closed with a reason.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.3(c); CORE AST-15, AST-16, AST-17, PMS-14; PR03 4.9; SME:TB

Open question (F4 file): Does a lease return or a transfer inside a corporate group count as leaving control? (counsel)

## Grounding

Tag: PARTIAL. REUSE: dispose with date, method and reason; disposed is terminal; retention anchor `asset.disposed` on the disposal date; children, transfer and custody guards; holds (PEN-37). NET-NEW (Round 1 glue): the `IDisposalGuard` list, a pack reason list on dispose, a recorded decision for open clocks and out-of-service orders, and the person-only and verb guard.

- `AssetService.DisposeAsync` `Assets/AssetService.Status.cs:297-342`: disposal date required (`errors["disposalDate"]`), no future date, method up to 100 characters, `ReasonAsync(RetirementReasons)` ("Choose a reason for disposal."), blocked by active children, an open transfer (`:317-320`) and custody (`:323`); retention stamp `retention.StampAsync(RecordType, asset.Id, asset.RetiredAt.Value, ct)` (`:337`); audit `asset.disposed` (`:339`); route `POST /assets/{id}/dispose` `assets.edit` (`AssetEndpoints.cs:76-77`); disposed is terminal (`:299`).
- Anchor `asset.disposed` = `Asset.DisposalDate` (`RetentionAnchors.cs:98-100`); record type `asset` event `retired` (`system-seed.json:183`).
- Reasons come from the core list "retirement reason" (`AssetService.Status.cs:20`, seed `baseline-config.json:26`); a pack list is a separate list found by code (`PackConfigLists.cs:26-118`) that the dispose path does not read.
- No check on holds, open out-of-service, open regulated clock or open work orders in dispose (`DisposeAsync` reads children, transfers, custody only). Searched `OpenClock`, `ClockDecision`, `IAssetLifecycleGuard`, `IDisposalGuard`.
- Nearest patterns: pack switch-off block (`PackSwitchService.cs:75-88`, `config.pack_switch.blocked`) and `IReturnToServiceGate` (`EquipmentR12Contracts.cs:79`).
- Holds: `app.hold` (`M099:406-433`), `HoldService` (`Holds.cs:21`).

F4- findings:
- F4-FLT-17-1: PMS-14 and AST-16 are cited as built for the asset path; they are not (PMS-14's decision is for retiring a PM, `PmScheduleService.cs:456`).
- F4-FLT-17-2: "date required" is built; "reason from a pack list" is not (core list only).
- F4-FLT-17-3: a transfer between own sites is a location move, not a disposal (`DisposeAsync:317-320`); true in code.
- F4-FLT-17-4: the acceptance says "certified or closed with a reason"; a hold is lifted only by the certification record (FL12, no override), so "closed with a reason" for a hold means certification as `repair_unnecessary` with its written reason. Only clocks and out-of-service orders take a recorded decision.
- F4-FLT-17-5: dispose uses `assets.edit`, the same verb as every asset edit (FLT-57 adds `fleet.approve` for a vehicle).

## Design

- `IDisposalGuard` (additive, `Assets.Contracts`): `string Code`, `Task<IReadOnlyList<DisposalBlocker>> CheckAsync(Guid assetId, ct)`; a `DisposalBlocker {kind, id, label, since, acceptsDecision}`. Implementations register through DI in the owning module (hold and out-of-service in Assets, regulated clock in Work). Which guards run for an asset is data: class `pack_config.disposal_guards` (Fleet R1: `open_hold`, `open_out_of_service`, `open_regulated_clock`); a class with none runs none, so core behaviour is unchanged. The existing children, transfer and custody checks stay first.
- `DisposeAsync` additions (one transaction, asset row locked `FOR UPDATE`): (1) person-only and verb guard (FLT-56, FLT-57); (2) reason from the class pack list when `pack_config.disposal_reason_list` is set (a reason id from another list is 422); (3) run guards; unresolved blockers answer 409 `disposal_blocked` with the list and write `assets.disposal.blocked` in its own transaction; (4) on success set date, method, reason as built, close the cleared clocks, write `asset.disposed` with `reasonCode` and `decisionIds` in its payload.
- Recorded decision: new table `app.asset_disposal_decision` (org_id, id, asset_id, blocker_kind clock or out_of_service, blocker_id, decision `closed_with_reason` or `ended_by_owner_change`, reason 10 to 500 characters, decided_by, decided_at; immutable; tenant table with FORCE RLS, composite PK, no DELETE, row_version). Route `POST /assets/{id}/disposal-decisions` (`fleet.approve` at the site, person only) refuses a hold (422 `decision_not_allowed`: a hold clears only by the certification record). The decision ends the clock instance through the existing clock cancel action with the decision's reason when the dispose completes; a clock the existing action cannot end stays a blocker (the build verifies and reports).
- Data: `config_lists` item `fleet_disposal_reasons`: Sold, Lease returned, Transferred to another carrier or entity, Scrapped, Stolen or lost, Other. The disposal date is the `asset.disposed` retention anchor as built; nothing is deleted (row counts asserted in a test). A transfer between own sites never runs the guard list.
- Retention record type `asset_disposal_decision` (module assets, table `app.asset_disposal_decision`, follows `asset` through `asset_id`, purge false, no own anchor). RS: retention (the anchor date is the pack's disposal date), roles, audit.
- Audit: `assets.disposal.blocked` (own transaction, blockers list), `assets.disposal.decision_recorded` (same transaction), `asset.disposed` (existing, payload extended). Screen: the existing dispose dialog shows the pack reason list, the blockers and, for clocks and orders, the decision form.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a vehicle sold with an uncertified defect is the sale an auditor remembers; block it and say which defect [INF].
- Walter Fontaine [SME]: the disposal date starts the retention clock for the whole file, so it must be a typed, checked date, never "today by default" [INF].

## Acceptance

### FLT-17-AC1: open DVIR hold blocks disposal until certified (source acceptance)
- **Given** vehicle T-101 at Depot North with an active hold placed 2027-05-02 for a DVIR defect awaiting certification, and Hannah Pruitt with `assets.edit` and `fleet.approve` at Depot North
- **When** on 2027-05-08 she disposes it with date 2027-05-08 and reason "Sold"
- **Then** the answer is 409 `disposal_blocked` listing `{kind: hold, label: "DVIR defect awaiting certification, held since 2027-05-02"}`, `acceptsDecision` false; the asset stays active, no disposal date is set, and `assets.disposal.blocked` is written; after the certification record lifts the hold on 2027-05-09, the same request on 2027-05-10 with date 2027-05-10 succeeds

### FLT-17-AC2: date, pack reason, retention anchor, nothing deleted
- **Given** vehicle T-102 with no blockers
- **When** Hannah disposes it with date 2027-05-10, reason "Lease returned" (from the pack list) and method "Returned to lessor", and then tries date 2027-06-30 on a different vehicle on 2027-05-10, a missing reason, and a reason id from the core retirement list
- **Then** the first succeeds, `asset.disposed` carries reasonCode `lease_returned`, the `asset.disposed` retention anchor is 2027-05-10, the asset, its history, holds, records and files are all still readable (row counts unchanged); the other three are 422 (future date, "Choose a reason for disposal.", reason not in the pack list)

### FLT-17-AC3: open regulated clock needs a recorded decision; a hold never does
- **Given** vehicle T-103 with an open regulated clock instance and an open hold
- **When** Hannah posts a decision for the clock with reason "Vehicle sold; periodic report no longer owed" and for the hold, then disposes
- **Then** the hold decision is 422 `decision_not_allowed`; the clock decision writes `assets.disposal.decision_recorded`; disposal stays blocked by the hold; once the hold is certified, disposal succeeds in one transaction, the clock instance ends with the decision's reason and the decision row is immutable

### FLT-17-AC4: transfer between own sites is not disposal; verbs and person (negative)
- **Given** T-104 with an open hold, Luis Ortega with `assets.edit` but no `fleet.approve`, and an API key with both verbs
- **When** Hannah transfers T-104 from Depot North to Depot South (approved), Luis disposes T-105, and the key disposes T-105
- **Then** the transfer completes and writes no disposal row and runs no guard; Luis gets 403 (verb missing); the key gets 403 `regulated_action_person_only`, `assets.protectedfield.refused` is written, and T-105 is unchanged

### FLT-17-AC5: isolation with negative control
- **Given** T-101 in Alpha at Depot North, an administrator of Bravo and an Alpha user whose `fleet.approve` is at Depot South only
- **When** each calls `POST /assets/{T-101}/dispose` and `POST /assets/{T-101}/disposal-decisions`
- **Then** both get the same 404 as an unknown asset and no decision row or audit row exists; negative control NC1 (Hannah lists decisions of her vehicle, 200) and NC2 (Hannah records a decision for her own clock, 201)

### FLT-17-AC6: concurrency and the same-transaction audit
- **Given** two disposers sending the same dispose of T-106 at once, and a hold placed on T-106 at the same moment
- **When** the requests run, and then run again with a failing audit writer
- **Then** the asset row lock serializes them: one dispose succeeds or is blocked by the hold placed first, the other gets the existing terminal-state refusal (409) or a refusal to place a hold on a disposed asset; with the failing writer nothing changes (date, reason, clock end, decision, audit roll back together)

## Deferred

The DVIR hold (FLT-30), the official out-of-service order (FLT-48) and the clock content arrive in R2 to R4; R1 builds the guard list and tests it with holds that exist today (PEN-37), the existing out-of-service episode and a test clock template. The vehicle file packet after disposal and the "files in retention" list are FLT-51 and FLT-52 (R4). Whether a lease return or a transfer inside a corporate group is leaving control is a counsel question (F4 open question 11, FL30); the product records the choice made by the person, it does not decide.
