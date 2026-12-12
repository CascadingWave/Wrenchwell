---
id: REC-01
title: "Pack switch and scope notice"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-01; grounding G1 (REC-01); Addendum PD1, PD32"
tag: PARTIAL
decisions: ["PD1", "PD32", "RD2", "RD7", "Run 12 S1 (notices)", "Run 14 F1306 (turns_on)"]
owner-overlap: "REC-02 (content version), REC-04 (switch-off), REC-03 (new core-kind levels are gated), REC-16/31/48/57 (later rounds add turns_on items)"
screens: ["regulated-records/settings (lazy)", "packs switch dialog (existing)"]
components: ["Packs.Content/regulated_records/regulated_records.pack.json", "PackNoticeService (existing)", "PackSwitchService (existing)", "GET /regulated-records/settings", "IPackSwitches.IsActiveAsync"]
---

# REC-01 - Pack switch and scope notice

## Requirement

**Pack switch and scope notice.** The pack is switched on per organization or site. When on, a notice on the pack settings screen states: the pack supports a customer's program and does not make it compliant; whether Part 11 applies is for the customer's counsel or quality team; Part 11 reaches records kept under FDA record requirements and does not reach records required by Part 117 unless another rule also requires them; the content version and effective date. The screen also lists every behaviour the switch turns on. Priority: Must (Pack-1). Source: S11 11.1(b), (i); PLT-12; D12; WOM-52; SME:WF, PN. Per Addendum PD1 the acceptance is worded for NEW screens, notice, settings and reports: existing Run 9 signing services keep working for every tenant, and reads and existing signature levels never stop.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- The switch, the reason, the audit row and the notice confirmation exist: `Config/PackSwitchService.cs:60-150` (notice check `:72-80`, audit row with family, pinned version and notice versions). The notice mechanism (`statements`, `turns_on`, `text_status`, `citation`) is `Config/PackNotices.cs:40-70,210-224`.
- The pack is a catalog row only (`Data/Seed/system-seed.json:18`); there is no `regulated_records` content folder and nothing reads the switch (`Config/PackSwitchService.cs:34` constant; `Identity/SignInService.cs:223` constant, no call site).
- Run 9 signing, level and step-up services never read this switch; PD1 keeps that (no behaviour change for existing tenants).

## Design

- NEW data: `Packs.Content/regulated_records/regulated_records.pack.json` with notice `regulated_records.scope` v1 (`text_status "placeholder"`, `citation "21 CFR 11.1"`, four statements all `counsel_to_confirm`, one in group `switch_off`) and the R1 `turns_on` list (spec 3.3). No regulation text outside `citation`.
- NEW read `GET /api/v1/regulated-records/settings` (`configuration.view`): notice, `turns_on`, pinned content version, confirmed notice versions, switch state and reason. Off = 404 with the unknown-resource body. Frontend: lazy route, nothing in the main bundle.
- Gate (PD1): the pack is consulted only for this read and for saving a level of a core kind (REC-03). No existing route changes behaviour.
- Switch change is audited already (who, when, why, family, pinned version, notice versions); no new event.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): the notice must say plainly that Part 11 does not reach Part 117 records unless another rule also requires them [SME]. Identity lens (Priya Nair persona): a list of what the switch turns on lets an administrator brief the quality team before the switch-on [SME]. Counsel confirms every statement (F3 Q1); all four are `counsel_to_confirm`.

## Acceptance

### REC-01-AC1: notice, behaviours and version show when the pack is on
- **Given** Northfield Devices (organization Alpha, synthetic), site Plant 1, administrator Mara Quinn with `configuration.edit` at all sites, and the notice confirmed at version 1 when she switched the pack on with the reason "Start validation pilot"
- **When** Mara opens the regulated records settings screen
- **Then** it shows the four statements, the six R1 behaviours from `turns_on`, content version 1.0.0 with its effective date and citation, and the audit row `pack_switch.changed` carries Mara's id, the reason, the pinned version and the notice version

### REC-01-AC2: with the pack off no new pack screen shows and existing signing is unchanged (negative control)
- **Given** the pack is off for Alpha and a technician Dana Ortiz with an old signed record
- **When** Dana's session calls `GET /regulated-records/settings`, and then signs a work-order step and reads the old record's signatures and verify
- **Then** the settings call answers 404 with the unknown-resource body, the step signing succeeds exactly as before, and the old record still lists and verifies (no Run 9 service reads the switch)

### REC-01-AC3: switch-on needs the current notice, and replays are safe
- **Given** the pack is off and notice version 1 in force
- **When** Mara posts the switch-on with no confirmation, then with a stale version, then with version 1 twice at the same instant from two tabs
- **Then** the first is refused 409 `ConfirmationRequired`, the second `StaleNotice`, and exactly one `pack_switch` row and one audit row exist after the two identical requests (the advisory lock makes the second see the first)

### REC-01-AC4: tenant and site isolation with a control
- **Given** Alpha's pack on at Plant 1 only (site override) and Nadia Cole, administrator of organization Bravo, whose pack is off
- **When** Nadia reads the settings and posts a notice confirmation naming Alpha's pack id, and Ravi Menon (Alpha, scoped to Plant 2) reads the settings for Plant 1
- **Then** Nadia's settings read answers 404 and the confirmation changes nothing in Alpha; Ravi sees Plant 2 as off (404); control: Mara at Plant 1 reads 200 and Plant 2's state is not changed by Plant 1's switch

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC01_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
