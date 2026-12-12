---
id: FDA-01
title: "Pack switch and scope notice (Food)"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-01 (F2.1); grounding G4 (FDA-01); Addendum PD1, PD32"
tag: REUSE
decisions: ["PD1", "PD32", "FD1", "HR16", "D9"]
owner-overlap: "FDA-02 (content version shown), FDA-04 (notice wording), FDA-57 (R8 switch-off blocker), FDA-05 (menu and lists)"
screens: ["food (home and empty states)", "settings/packs (notice route)"]
components: ["food/food.pack.json notice food_applicability v1", "PackSwitchService", "PackNoticeService", "menu.ts Food literal (packCode food)", "features/food lazy routes"]
---

# FDA-01 - Pack switch and scope notice

## Requirement

**Pack switch and scope notice.** The Food pack is switched on per organization or site. When on, a notice on the pack settings screen states: the pack records, it does not certify; whether a rule applies is for the customer's counsel or food safety team; the sources and versions the pack content cites. Switching the pack off never deletes or hides retained records. Acceptance (F2): with the pack off, no food screens or fields show; with it on, the notice shows the content version and effective date; turning it off keeps every record readable, exportable and under retention. Priority: Must (Pack-1).

## Grounding

Tag: REUSE (data plus one menu literal). Source: G4 FDA-01, re-verified on main 6bc2978c.

- Pack row `{code food, installed_version 1.0.0}` exists (`Data/Seed/system-seed.json:17`); no `Packs.Content/food` folder, no Food module, no Food menu literal.
- Switch per organization or site with reason, audit and content pin, 409 `pack_switch_blocked` while blockers are open (`Config/PackSwitchService.cs:17-30`); notice engine `Config/PackNotices.cs:36-44` (notice versions, confirmation audited `config.packnotice.confirmed`).
- Menu gating by `packCode` (`frontend/src/app/shell/menu.ts:127-130`); with the pack off creation answers 404, records stay readable (HR16).
- F2 premise "pack settings screen" is the existing notice route; no new screen for the notice.

## Design

- `food.pack.json` notice `food_applicability` v1: `statements[]` (records_not_certifies, applicability_is_for_counsel, sources_and_versions_cited, part_117_and_part_11_for_counsel) each `counsel_to_confirm true`; a `not_read` group naming the unread source sections; `turns_on[]` lists the content classes. No claim word even negated (spec 3.2).
- A Food menu literal `{label 'Food', route '/food', permission 'pack_records.view', packCode 'food'}`; lazy `features/food` with empty-state lists. R5 adds no switch-off blocker (FDA-57 is R8).
- Counsel questions F2 Q1 to Q15 are recorded in the notice statements, never asked.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Food safety lens (Walter Fontaine persona): the notice must say the product records and does not decide whether a rule applies [SME]. Floor lens (Rosalie Thibodeaux persona): when the pack is off the technician must not see food fields at all, so the screens stay clean [SME].

## Acceptance

### FDA-01-AC1: notice shows version and effective date when on
- **Given** Prairie Foods (organization Alpha, synthetic), site Plant 1, the pack off, and Priya Nair (administrator)
- **When** Priya switches the Food pack on for Plant 1 with a reason and confirms the notice
- **Then** the notice screen shows content version 1.0.0, its effective date and the citation, the four statements and the unread-sections group, one `config.packnotice.confirmed` row exists, the Food menu appears, and none of the notice words claims compliance

### FDA-01-AC2: pack off hides screens but keeps records
- **Given** Plant 1 has a flag set on asset FP-12 and one `food_broken_part` record, then the pack is switched off with no open blocker
- **When** Dana Ortiz opens the menu, tries `POST /food/broken-parts`, and then reads, exports and filters the existing broken-part record
- **Then** the Food menu and food fields are absent, the create answers 404, the existing record reads and exports 200, and its retention is unchanged

### FDA-01-AC3: replay of the switch (concurrency)
- **Given** a switch-on request with operation id OP-31
- **When** the same call is sent three times, two at the same instant
- **Then** exactly one switch row and one audit row exist and the others answer the same result

### FDA-01-AC4: tenant isolation with a control
- **Given** Alpha's pack state, Nadia Cole (administrator of organization Bravo, Food off) and Ravi Menon scoped to site Plant 2 only
- **When** each reads the notice or switches the pack for the Alpha Plant 1 scope
- **Then** both get 404 with the same body and nothing changes; control: Priya at Plant 1 reads it, 200, and a Bravo switch only touches Bravo

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA01_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
