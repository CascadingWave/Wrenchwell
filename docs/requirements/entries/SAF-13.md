---
id: SAF-13
title: "Rule families chosen per site, never decided by the product"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-13 (F1-A); grounding G1 (SAF-13); CG-PLT-12"
tag: REUSE
decisions: ["Run 12 Addendum S3", "Run 12 Addendum S4", "Run 12 Addendum S30", "F1 D9", "F1 D10", "PEN-52", "PLT-12", "PLT-16"]
owner-overlap: "PLT-12 (pack switch, Closed), PEN-52 (switch-off block), SAF-12 (notice per family), PLT-16 (permission per site)"
screens: ["Packs (existing admin screen, grouped by umbrella)"]
components: []
---

# SAF-13 - Rule families chosen per site, never decided by the product

## Requirement

**Rule families chosen by the customer.** The pack lets an administrator, per site, choose which rule families the site wants to track (energy control; permit-required confined space; hot work; powered industrial trucks; overhead cranes; PPE assessment; hazard communication; process safety; electrical lockout and tagging; construction circuit tagging). The choice is recorded with who and why. **The product never decides applicability.** Turning a family off hides its entry points but never hides or deletes retained records (PLT-12, D10). Extension point: PLT-12 (pack switch), PLT-16 (permission per site).

Priority (F1 file): Must (Pack-1)

Source (F1 file): CORE PLT-12; DEC D9, D10; SME:WF

Open question (F1 file): Whether to show a short "who this usually covers" hint per family, or none

## Grounding

Tag: REUSE. A family maps to one `platform.pack` row, switched per organization and per site with a recorded reason. NET-NEW is data (ten pack rows and ten content files) plus one nullable catalog column `umbrella_code` so the Packs screen can group them.

- Per-site switch, site override wins: `PackSwitchService.Effective` `BE/Wrenchwell.Modules.Config/PackSwitchService.cs:253`; `ck_pack_switch_scope_site` M006 generated `:269`; `ActiveAsync` `:219-240`.
- Who and why: `change_reason` and `created_by` (M006:42,46); the list view returns them (`PackSwitchService.View`).
- Hides entry points, never records: class remark `PackSwitchService.cs:15-19`; pack records readable while off (AM-09) `Modules.Retention/PackRecordSupport.cs:107-110`; creation needs the pack in force `IPackActivityGuard` `Config.Contracts/ConfigR7Contracts.cs:56`, `Config/PackSwitchGuards.cs:50-64`.
- Switch-off block with open permits, regulated clocks, pending signatures and holds: PEN-52, `PackSwitchService.cs:27-31` and `:75-88`, event `config.pack_switch.blocked` `ConfigR7Contracts.cs:14`.
- Permission: `configuration.edit` per site `ConfigEndpoints.cs:89-90`.

SAF findings:
- SAF-13a: F1 names ten families inside one "pack"; the code switches per `platform.pack`, so ten families are ten pack rows under the umbrella `safety` (ruling S3). Each is registered by one `*.pack.json` loaded by `PackLoader`.
- SAF-13b: "never hides retained records" holds for pack records, but a switch-off is refused while open permits, clocks, signatures or holds exist (PEN-52); F1 does not mention that block, so the admin message must show it.
- SAF-13c: "administrator" matches `configuration.edit` (Administrator baseline).

## Design

- Ten pack rows (codes `safety_energy_control`, `safety_confined_space`, `safety_hot_work`, `safety_powered_trucks`, `safety_overhead_cranes`, `safety_ppe`, `safety_hazcom`, `safety_process_safety`, `safety_electrical_tagging`, `safety_construction_tagging`) in `system-seed.json`, each with `umbrella_code = 'safety'`. The existing catalog row `safety` stays as the umbrella with no content. One additive nullable column `platform.pack.umbrella_code` (catalog table, no org_id; new migration, number assigned at build). Every record type, clock template, permit template and hold of a family carries that family's `pack_code` (existing columns).
- Switch: unchanged route `POST /packs/{id}/switch` (`configuration.edit`, per site). Turning a family off hides its entry points: menu items and routes name their family; the server answers `GET /packs/active?siteId=` (view of the existing `ActiveAsync`; the route is added, `.SignedIn()`, if not already mapped) and the menu hides items of families that are off. Records stay readable (AM-09).
- PEN-52 blocks are shown in the admin message: the 409 body lists counts by kind (open permits, regulated clocks, pending signatures, holds), exactly as built; this entry adds a test, no code.
- "Who usually covers" hint: manifest `family_hint` optional text, shipped absent (counsel decides); resolves the F1 open question as "none shown".
- Product never decides: no Worker job, import or rule calls `PackSwitchService.SetAsync`; structural test over callers.
- Audit: existing `pack_switch.changed` (reason, user, site, family code in payload) and `config.pack_switch.blocked`; same transaction. Retention: no new record type. RS: isolation (switch rows are tenant data; the pack catalog is shared), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the customer decides which families apply, with counsel; the switch reason is the record of that decision.
- Priya Nair [SME]: switching off must not look like deleting; the message must say records stay and name what blocks.

## Acceptance

### SAF-13-AC1: choose families per site with reason (source acceptance)
- **Given** organization Alpha with sites Plant 1 and Plant 2, all ten family packs off, and Dana Whitfield with `configuration.edit` at both
- **When** on 2027-02-01 Dana switches `safety_confined_space` on for Plant 1 with reason "Plant 1 has two permit-required spaces (tank T-4, pit P-2)" and the notice confirmation
- **Then** the effective state is on for Plant 1 and off for Plant 2, `GET /packs/active?siteId=<Plant 2>` does not list it, the switch list shows who, when and the reason, and the other nine families stay off

### SAF-13-AC2: switching off hides entry points, never records
- **Given** `safety_energy_control` on at Plant 1 with one locked pack record "LOTO-PRESS-3" and no open permits, clocks, signatures or holds
- **When** Dana switches it off with reason "Site closed the press line" on 2027-09-01
- **Then** the Safety menu items of that family disappear at Plant 1, `GET /pack-records/{id}` of LOTO-PRESS-3 still returns 200, and creating a new record of the family's type answers 404 (same body as an unknown type)

### SAF-13-AC3: PEN-52 block is surfaced (negative)
- **Given** the pack on at Plant 1 with one open permit and one pending signature
- **When** Dana switches it off
- **Then** the request answers 409 with a message that lists "1 open permit, 1 pending signature" and that records are kept; `config.pack_switch.blocked` is audited and the switch stays on

### SAF-13-AC4: only a person with the verb at that site
- **Given** user Luis Ortega with `configuration.view` only, and a second administrator granted `configuration.edit` at Plant 2 only
- **When** Luis switches a family on, and the Plant 2 administrator switches a family on for Plant 1
- **Then** both get 403 and no `app.pack_switch` row is written

### SAF-13-AC5: isolation with negative control
- **Given** Alpha's family switches and an administrator of organization Bravo
- **When** Bravo's administrator lists switches and calls `POST /packs/{id}/switch` for Alpha's site id
- **Then** the list shows only Bravo rows, the post answers 404 with the unknown-site body; negative control NC1 (Alpha administrator lists, sees own rows) and NC2 (Alpha administrator switches, 200)

### SAF-13-AC6: audit and the product never decides
- **Given** any switch change
- **When** it is saved
- **Then** one `pack_switch.changed` row is written in the same transaction with user, reason, site and family code; a structural test finds no caller of `PackSwitchService.SetAsync` in the Worker, Imports or Automation projects

## Deferred

None. The "who usually covers" hint text, if wanted, is counsel's (S30).

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
