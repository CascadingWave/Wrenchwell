---
id: HCF-51
title: "Switch-off blocked while a regulated record or clock is open; records stay readable"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-51; G1 HCF-51; Addendum HR16"
tag: PARTIAL
decisions: ["HR16","HR17","D10","PLT-12"]
owner-overlap: "HCF-19..25 (R2), HCF-50, PackSwitchService, PackBlockKinds"
screens: ["Pack switch screen (existing) with blocker list"]
components: ["OpenRegulatedRecordPackBlocker","PackBlockKinds open_regulated_record","blocks_switch_off content key"]
---

# HCF-51 - Switch-off blocked while a regulated record or clock is open; records stay readable

## Requirement

The pack switch is blocked while any impairment is open or any regulated life-safety clock is open; records stay readable, exportable and under retention after switch-off. Priority Must.

## Grounding

Tag: PARTIAL. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- `Config/PackSwitchService.cs`: `SitesLosingAsync :194`, `BlockersForAsync :210`, 409 `pack_switch_blocked`, audit `config.pack_switch.blocked`; preview `GET /packs/{id}/switch-blockers`.
- Blockers registered `Hosting/R7Registration.cs:49-52` (Permit, Clock, PendingSignature, Hold); kinds closed list `Config.Contracts/ConfigR7Contracts.cs:31-38`; counts keyed by it (`PackSwitchService.cs:214-215`); `BlockedMessage` `:267-276`.
- Clock blocker `Work/PackSwitchBlockers.cs:43-58` already covers a location clock if the template has `pack_id` and `regulated`. Pending-signature blocker only fires with a required slot unsigned (`Retention/R7PackRecordHooks.cs:18-42`).
- Readable after off `Retention/PackRecordService.cs:1536-1541`; off-pack creation 404 (`Retention/PackRecordSupport.cs:351-390`), writes 409 `pack_not_active`. Export after off is not verified.

## Design

Code: `OpenRegulatedRecordPackBlocker : IPackSwitchBlocker` in Retention over `app.pack_record` with `closed_at IS NULL` for record types whose content sets `blocks_switch_off: true` (validated bool, additive key on the record type item, `PackManifestValidation.cs:252`), site from `pack_record.site_id`, label from record number; kind `open_regulated_record` added to `PackBlockKinds.All` and `BlockedMessage`; registered beside the existing four; no pack literal. R2 marks `hcf_impairment` and fire watch. A test fixes that impairment clock templates are `regulated` with `pack_id`. An impairment opened in error blocks until closed by addendum (conservative). Conditional M292 if record types are typed rows. Reads and exports of retained records after off are tested. Tenant: counts only the caller's org and sites.

## Acceptance

### HCF-51-AC1: open impairment blocks switch-off (source acceptance)
- **Given** open impairment IMP-12 at North Campus and the Healthcare pack on
- **When** the administrator switches the pack off for that site
- **Then** 409 `pack_switch_blocked` with `open_regulated_record` count 1 naming IMP-12, `config.pack_switch.blocked` audited, the pack stays on

### HCF-51-AC2: closed records do not block, and records stay readable
- **Given** IMP-12 closed over a restoration, and a closed test record
- **When** the pack is switched off
- **Then** the switch succeeds, both records are still readable and exportable, and creating a new impairment answers 404

### HCF-51-AC3: site-scoped and clock cases (negative control)
- **Given** an open impairment at South Campus only, and an open regulated clock with `pack_id` on North Campus
- **When** the administrator switches off North Campus
- **Then** the South impairment is not counted, the North clock is counted under `open_regulated_clock`

### HCF-51-AC4: cross-org and replay
- **Given** org B with an open impairment, and the switch-off request replayed with one operation id
- **When** org A switches off
- **Then** org B records are never counted, and the replay returns the same blocked answer with one audit row per distinct request

## Deviations and open points

Ruling for Owner: an impairment opened in error still blocks until closed by addendum (HR16). O2 (typed record types, M292) in the round spec.

## Deferred

A force switch-off override (none, D4); pack-off export UI beyond tests.

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
