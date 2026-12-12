---
id: SAF-60
title: "Idle and standby cranes"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-60 (Should, Pack-2); CORE GAP G7; AST-15, PD24, PMS-03, WOM-47"
tag: PARTIAL
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S1", "Run 12 Addendum S11 (regulated clock pattern)", "Run 12 Addendum S27", "PEN-38", "PEN-28", "D2a"]
owner-overlap: "SAF-59 (tiers), SAF-61 (return to service), SAF-58, WOM-47, PEN-38 idle status"
screens: []
components: []
---

# SAF-60 - Idle and standby cranes

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-60 | **Idle and standby cranes.** A crane idle for 1 month or more but less than 6 months must have a frequent-tier inspection before being placed in service; a crane idle for more than 6 months needs a complete inspection (frequent and periodic tiers) before service; **standby cranes are inspected at least semi-annually** (per source 1910.179(j)(4)(i) to (iii)). The pack records the date a crane became idle or standby and blocks a return-to-service sign-off until the inspection record exists. The source also names paragraph (m)(2) inspection requirements, which were not fully read. Extension point: AST-15 (standby), WOM-47, PMS-03; **CORE GAP G7**. | Should (Pack-2) | REG [V] 1910.179(j)(4)(i) to (iii); (m)(2) [U] partly read; CORE AST-15, PD24 | How does the system know a crane is idle? A manual event, or a meter |

## Grounding

Tag: PARTIAL (G4). REUSE: standby and mothballed status with a since date and idle days (G7 core part, PEN-38). NET-NEW: the idle-duration rule, the inspection gate, the return-to-service block.

Evidence:
- `AssetStatuses.Mothballed`, standby events, `IdleSince`, `IdleDays`, `MothballReviewOn`: `backend/src/Wrenchwell.Modules.Assets/AssetService.Detail.cs:100,107`; `GET /assets/idle` `PermitsDocumentsHoldsR5Endpoints.cs:150`, `AssetService.Detail.cs:148`; M099.
- Status clearance rule is for pack record statuses and hold restore, not asset status: `status_clearance_rule` `M095:340-352`, `PackRecordService.cs:~154`, `Assets/Holds.cs:129-200`; not found by `clearance` in `AssetService.Status.cs`.
- Return-to-service sign-off is work-order based (WOM-47): `CloseoutOutOfService.cs:63-95`.
- Regulated PMs are exempt from auto-suspend: `PmGenerator.cs:182`; hard maximum in months: `PmCalendar.cs:68-73`.

SAF findings (G4): F1 "how does the system know a crane is idle": answered by PEN-38, the status event is the manual event (confirmed by S19: a date recorded by a person, never inferred). F2 (m)(2) stays unresolved [U].

## Design

Idle date: a person moves a crane to standby or mothballed through the existing status change path (`AssetService.Status.cs`, existing status verb) and enters `idle_since` (site-local date, default today, not in the future). Additive column `asset_status_event.idle_since date null` (new migration, number assigned at build) holds the person-entered date; PEN-38's derived since date reads it first. Audit `assets.status.idle_recorded`. Never inferred from meters or inactivity.

Rule data (pack, S1; rule set `assets.idle_inspection`): idle from `idle_since` to the return date; months by `SiteDateMath.AddMonths`. At least 1 month and less than 6 months: required tier set {frequent}. 6 months or more: {frequent, periodic} (working default: exactly 6 months counts as "complete", the conservative reading of the source gap; recorded as open question 2 for counsel). Under 1 month: none. Standby crane: a regulated PM `ww_safety.crane_standby_semiannual` (hard maximum 6 months, citation as pack data, fixed schedule, `hard_max_action = block`, exempt from auto-suspend per S11 pattern) while the status is standby.

Gate: new core service `IReturnToServiceGate` (generic, rule-set driven, no pack branch) called by the asset status change from standby or mothballed to in service. It looks for sealed, passed inspection instances of the required tiers (`checklist_template.inspection_tier`, SAF-59) on the asset completed on or after `idle_since`. If any is missing: 409 `return_to_service_inspection_required` naming the missing tier, no status change, audited `assets.returntoservice.refused`. `GET /assets/{id}/return-readiness` (assets.view) lists what is required and what is present. When the gate passes, `assets.returntoservice.gate_passed` is written in the same transaction as the status event.

Retention: inspection instances keep their existing record type. Screens: none new (asset detail shows readiness). Protected attributes: none.

RS: audit, roles (a status change is blocked by data-driven rule), retention n/a.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the system must not guess that a crane is idle; a person says so and the date is the person's statement.
- Marcus Delacroix [SME]: show the readiness list on the asset so planning books the inspection before the return date, not on it.

## Acceptance

### SAF-60-AC1: idle 1 to 6 months needs the frequent tier
- **Given** crane CR-03 set to standby by a person with `idle_since` 2027-01-15, and a sealed passed frequent inspection dated 2027-03-10
- **When** on 2027-03-12 a user returns CR-03 to service
- **Then** the gate passes, the status becomes in service, and `assets.returntoservice.gate_passed` is written in the same transaction

### SAF-60-AC2: block without the inspection (negative)
- **Given** CR-03 with `idle_since` 2027-01-15 and no inspection after that date
- **When** the user returns it to service on 2027-03-12
- **Then** 409 `return_to_service_inspection_required` ("A frequent inspection must be recorded before this crane is returned to service") is returned, the status stays standby, and `assets.returntoservice.refused` is audited

### SAF-60-AC3: idle over 6 months needs both tiers
- **Given** CR-04 with `idle_since` 2026-06-01 and only a frequent inspection dated 2027-03-01
- **When** it is returned to service on 2027-03-05
- **Then** the gate refuses naming the missing periodic tier; after a sealed passed periodic inspection dated 2027-03-04 it passes

### SAF-60-AC4: idle date is a person's entry (negative)
- **Given** a person entering `idle_since` 2027-04-01 on 2027-03-15 and an integration trying to set the status by import
- **When** each is submitted
- **Then** the future date is refused 422, the import-set standby has no `idle_since` and is refused by the person-only guard; nothing is inferred from meters

### SAF-60-AC5: tenant isolation with negative control
- **Given** CR-03 of Alpha, a Bravo user and an Alpha user whose sites exclude the crane's site
- **When** each calls `GET /assets/{id}/return-readiness` and attempts the return
- **Then** both get 404 identical to an unknown asset; negative control NC1 is the in-site user getting the readiness list (200), NC2 is the in-site user's refused return (409)

### SAF-60-AC6: standby semi-annual inspection and concurrency
- **Given** CR-05 on standby with last completed inspection 2027-01-20, and two users submitting the return in the same second
- **When** the PM engine runs and both returns arrive
- **Then** the standby PM's hard maximum date is 2027-07-20 and escalation follows S11; the two returns produce one status event and one gate row, the second getting 409 "already in service"

## Deferred

Paragraph (m)(2) inspection requirements were not fully read [U]; owner: practitioner and counsel review (S30); no behavior is built for it.

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Exactly 6 months idle counts as a complete inspection (S38; counsel question). The idle return on the asset status route checks the idle tiers; confirmations and the designated person apply to the signed work-order return (F782, Rulings for Scott). The orchestrator closes after merge.
