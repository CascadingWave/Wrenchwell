---
id: SAF-58
title: "Out of service stays out"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-58 (Must, Pack-1); CORE GAP G18 (closed in code); WOM-47, D2a"
tag: PARTIAL
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S27", "PEN-31 (Operator assets.view)", "D2a", "WOM-47"]
owner-overlap: "SAF-57 (the pre-use submit), SAF-59, SAF-60, SAF-61 (return to service), PLT-53 (scan sign-in), PEN-43"
screens: []
components: []
---

# SAF-58 - Out of service stays out

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-58 | **Out of service stays out.** When a truck, crane or other flagged asset is out of service after a failed check, scanning its QR shows a banner "OUT OF SERVICE: reason", and a new pre-use check **cannot be submitted as passed** until return to service is recorded (WOM-47, D2a). A truck "not in safe operating condition", one that emits hazardous sparks or flames, or one that is overheated stays out until the cause is fixed and recorded. The Operator role can see the asset's status. **Acceptance:** Given an out-of-service truck, when an operator submits a pre-use pass, then it is refused with the banner. | Must (Pack-1) | REG [V] 1910.178(q)(1), (q)(8), (q)(9); 1910.179 (out-of-order signs, partly read); CORE WOM-47, D2a | Operator role read access to status: CORE GAP G18 |

## Grounding

Tag: PARTIAL (G4). REUSE: status shown at scan, Operator reads status (G18 closed). NET-NEW: refuse a pass on an out-of-service asset, banner with the reason.

Evidence:
- Scan resolve returns `asset.Status` and open holds but not the reason: `backend/src/Wrenchwell.Modules.Labels/LabelService.cs:226-227`.
- The reason lives in asset detail: `AssetService.Detail.cs:73`.
- Pre-use submit has no status check: `InspectionService.cs:~732-815`.
- Accidental guard only: non-regulated PM instances are suspended while out of service (`PmGenerator.cs:182`); a regulated or keep-running pre-use PM would accept a pass.
- Operator and Driver hold `assets.view`, pinned by a structural test (PEN-31 entry): `TenantProvisioning.cs:75`.
- Return to service exists (D2a): `CloseoutOutOfService.ReturnToServiceAsync` `:63-95`.

SAF findings (G4): F1 the banner text with reason needs the scan payload extended. F2 "D2a return to service" is built, but PMS-14 "return to service shows all overdue regulated items" is still the constant "Not available yet" (`CloseoutService.cs:56,169`); that constant is not this row's work and stays (recorded, not changed).

## Design

Core, no pack branch (applies to every asset):
- `ScanResult` gains `outOfServiceReason` (text, null when in service) and `outOfServiceSince` (timestamp), read from the open `asset_status_event` episode. The scan screen shows the banner "OUT OF SERVICE: <reason>" first on the page for any role that can read the asset.
- `SubmitPreuseAsync` and the PEN-43 attached-checklist path refuse a pass when `asset.Status = out_of_service`: 409, code `asset_out_of_service`, message "OUT OF SERVICE: <reason>. This truck cannot be checked as passed until it is returned to service." A submission with a failed item is still accepted (it records the defect, SAF-57) and does not open a second episode.
- The guard runs before any write; a refusal writes no row. Like other state refusals, it is not an audit row (PEN-13-AC7 convention); the banner and refusal are covered by tests.
- Banner visibility: the QR deep link opens the scan screen after sign-in; the no-friction sign-in question stays with PLT-53 and is not changed here (SFD notes Rosalie's concern; recorded in the spec open questions).

Permission: scan resolve and status read stay `assets.view`; submit stays `checklists.execute`. No new verb. Audit: none new for the refusal; return to service keeps its D2a events. Retention: none new. Screens: the existing scan screen only. Protected attributes: status is changed only by the OOS and return-to-service services (human actors; S27 extends the person-only guard to the return signature, see SAF-61).

RS: isolation (the reason is shown only to users who can already read the asset at that site), roles.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the banner must name the reason, because the next operator decides in seconds whether to wait or call the mechanic.
- Walter Fontaine [SME]: a refusal that explains itself is better than a silent suspend; the old accidental guard hid the check entirely.

## Acceptance

### SAF-58-AC1: pass refused with the banner reason
- **Given** truck T-014 at Plant 1 out of service since 2027-03-08 12:10 UTC with reason "Failed pre-use: Overheating", and operator Luc Arceneaux (Operator role)
- **When** Luc scans the QR and then submits a pre-use pass on 2027-03-09 at 06:05 America/Chicago
- **Then** the scan shows "OUT OF SERVICE: Failed pre-use: Overheating"; the submit answers 409 `asset_out_of_service` with the same reason, and no check row exists

### SAF-58-AC2: failed result still recorded; regulated PM does not bypass (negative control for the guard)
- **Given** the same out-of-service truck and a regulated pre-use PM that keeps running while out of service
- **When** Luc submits a check with "Other defect" failed
- **Then** it is accepted, one defect work order is created, no new out-of-service episode starts, and a pass from the same PM is still refused with `asset_out_of_service`

### SAF-58-AC3: tenant isolation with negative control
- **Given** T-014 of organization Alpha, an organization Bravo operator and an Alpha operator whose sites exclude Plant 1
- **When** each scans T-014 and submits a pass
- **Then** both get 404 with the same body as an unknown tag and never see the reason; negative control NC1 is the Plant 1 operator receiving the banner, NC2 is the Alpha site operator receiving 409 (proving the 404 comes from the guard, not the route)

### SAF-58-AC4: cleared after return to service (audit of the clearing)
- **Given** the repair recorded and return to service signed on 2027-03-10 under D2a
- **When** Luc submits a pass on 2027-03-11
- **Then** it is accepted, the scan shows no banner, and the return-to-service signature event written at 2027-03-10 is the only event that cleared the status (no event is written by the pre-use submit)

### SAF-58-AC5: concurrency at the moment of clearing
- **Given** a return to service and a pass submission arriving in the same second
- **When** both run
- **Then** the submit sees either the open episode (409) or the cleared state (200), never a pass recorded against an open episode; exactly one outcome is stored

## Deferred

None. PMS-14 "return to service shows overdue regulated items" remains a placeholder owned by core (finding F2).

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: the operator pre-use and scan banner on a real device (S28). Operator/Driver use the mobile pre-use path (the web pre-use route needs scheduling.view). The orchestrator closes after merge.
