---
id: REF-01
title: "Pack switch and scope notice"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-01 (PLT-12; D9; WOM-52; S84 84.106(a); SME:CL, WF); grounding G1 (REF-01); Run 14 Addendum RR4, RR27"
tag: REUSE
decisions: ["RR4", "RR27", "S4", "S30", "PEN-52", "FL26"]
owner-overlap: "PLT-12 and PEN-52 (switch and blockers, built), REF-02 (content versions shown), REF-03 and REF-29 (a provisional or repair clock blocks switch-off), REF-65 (retained records stay readable)"
screens: ["Refrigerant notice (refrigerant/notice, lazy route)", "Packs admin (admin/config/packs, notice dialog and Adopt action)"]
components: ["notices manifest item refrigerant_applicability", "PackSwitchService (as built)", "ww-pack-notice (additive group rendering)", "GET /refrigerant/content-summary", "ClockPackBlocker (as built)"]
---

# REF-01 - Pack switch and scope notice

## Requirement

**Pack switch and scope notice.** The pack is switched on per organization or site. A notice on the pack settings screen states: the pack supports a customer's program and does not make it compliant; whether a rule applies to an appliance is for the customer's counsel or environmental consultant; the pack never files with EPA; the rule-set content versions and effective dates in force; the sections of the source that were not read. The screen lists every behavior the switch turns on.

Priority (F5 file): Must (Pack-1)

Source (F5 file): PLT-12; D9; WOM-52; S84 84.106(a); SME:CL, WF

Open question (F5 file): none

Acceptance (F5 file): with the pack off, no REF screens, clocks or checks run; with it on, the notice and list show; switching on or off is audited with who, when and why; switching off is refused while open regulated clocks exist and lists them (PLT-12), and retained records stay readable, exportable and under retention.

## Grounding

Tag: REUSE. PLT-12 and PEN-52 are built; no core gap.
- Switch per organization and per site, dated rows, site override wins, reason mandatory, audited with who, when and why: `PackSwitchService.SetAsync` (`Modules.Config/PackSwitchService.cs:46-150`); the audit `pack_switch.changed` carries pack, scope, site, state, the pinned `content_version_id`, `notice_confirmations`, reason. Organization scope needs `configuration.edit` at ALL sites (`:66`); site scope at that site.
- Refusal of switch-off while regulated clocks are open, with the list: `SitesLosingAsync`, `BlockersForAsync`, 409 `pack_switch_blocked`, audit `config.pack_switch.blocked` in its own unit; `ClockPackBlocker` (`Modules.Work/PackSwitchBlockers.cs:42-57`) reads `work_order_clock` joined to a template with `pack_id` and `regulated`, so a REF clock of subject kind `review_task` is covered with no new blocker (F5-REF-01-2). The REF-03 provisional clock is a real clock row for that reason (RR14).
- Notice: manifest key `notices` (`Modules.Config/PackNotices.cs:22`); the switch-on needs every notice in force confirmed (422 `notice_confirmation_required`, `notice_version_stale`); routes `GET /packs/notices`, `POST /packs/{id}/notices/confirm`, `GET /packs/active`; frontend `features/safety/pack-notice.ts` and `features/config/packs.ts`.
- Pack-owned creation re-checks the switch FOR SHARE: `IPackActivityGuard.EnsureActiveAsync` (`Modules.Config/PackSwitchGuards.cs:48-68`, 409 `pack_not_active`).
- The platform pack row exists: `system-seed.json:20` `hvac_refrigerant`.

F5-REF-01-1: the notice statements are static text; "lists every behavior the switch turns on" is NOT built (nothing found by turnsOn or behaviours). Cheapest honest design: an additive `turns_on` list on the notice item (content-held) next to the statements, no new table.

## Design

- Content (file `hvac_refrigerant/hvac_refrigerant.pack.json`): notice `refrigerant_applicability` v1, `text_status: placeholder`, five statements each `counsel_to_confirm: true` (supports but does not make compliant; never files with EPA; whether a rule applies is for counsel; the rule set is the customer's choice; sections of the source not read), further statements with `group: "not_read"` naming the unread sections, and an item-level `turns_on[{code,label}]`. Section references only inside the `citation` property (the Parts 82 and 84 tripwire, REF-02).
- Additive validator: optional statement `group` (closed list `statement`, `not_read`) and optional `turns_on`. The notice version bumps only when a statement changes; `turns_on` is read from the newest content version in force, so a later round adding a behaviour does not force a re-confirmation.
- `GET /refrigerant/content-summary` (`refrigerant.view`): content versions with effective dates and status, rule sets in force, the not-read statements. The screen reads it beside `GET /packs/notices`.
- Pack off (spec 4.4): posts 409 `pack_not_active`; advisory, summary, appliance list, provisional list and port 404; stored transactions stay readable and exportable; the menu entry hides.
- Audit: reused `pack_switch.changed`, `config.pack_switch.blocked`, `config.packnotice.confirmed`. Retention: nothing is deleted by a switch-off.
- Screens: `refrigerant/notice` (shared `ww-pack-notice`, `data.noticeCode`), admin packs dialog as built.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the notice must say the product does not file with EPA and does not decide coverage; a switch with no reason on record is useless to an inspector [INF].
- Colette Landry [SME]: say which sections were not read, so nobody assumes the pack knows the rest of the rule [INF].

## Acceptance

### REF-01-AC1: pack off, nothing runs (source acceptance)
- **Given** organization Alpha with the pack switched off at Plant 1 and Tomas Reyes (Technician baseline with refrigerant view and create at Plant 1)
- **When** Tomas calls `POST /refrigerant/transactions` for an existing appliance, `GET /refrigerant/appliances/{id}/advisory` and `GET /refrigerant/provisional-clocks`
- **Then** the post is 409 `pack_not_active`, the other two are 404 with the same body as an unknown id, no clock or review task exists, the daily digest job writes no notification, and the menu entry "Refrigerant" is not offered

### REF-01-AC2: switch on shows the notice and the behaviour list; confirmation is required
- **Given** the pack off at Plant 1 and Ines Okafor with `configuration.edit` at Plant 1
- **When** she calls `GET /packs/notices?siteId=Plant1`, then `POST /packs/{id}/switch` `{scope: site, state: on, reason}` without a confirmation, then with `noticeConfirmations [{code: refrigerant_applicability, version: 1}]`
- **Then** the notice lists five statements each marked counsel to confirm, a `turns_on` list and the not-read statements; the first switch is 422 `notice_confirmation_required` with nothing written; the second turns the pack on and writes one `pack_switch.changed` row with the pinned content version and the confirmed notice version

### REF-01-AC3: audited with who, when and why
- **Given** the switch of AC2 and a second change by Ines, off then on, at Plant 1
- **When** she sends the change with an empty reason, then with the reason "Walk-in coolers start Monday"
- **Then** the empty reason is 422 `reason` and writes nothing; the accepted change writes one audit row naming her, the DB timestamp, the reason, scope, site and pinned version; the switch history keeps the closed row with `effective_to`

### REF-01-AC4: switch-off refused while a regulated clock is open; retained records stay readable
- **Given** the pack on at Plant 1, appliance "WC-2 circuit 1" with two stored transactions, and an open provisional clock on a review task of that appliance (clock template `ref.provisional`, regulated)
- **When** Ines calls `POST /packs/{id}/switch` `{scope: site, state: off, reason}`, then voids the provisional clock with a reason (REF-03) and repeats the call
- **Then** the first call is 409 `pack_switch_blocked` listing the clock (id, site, template name, started date), writes `config.pack_switch.blocked` in its own unit and changes nothing; the second call switches the pack off; afterwards `GET /refrigerant/transactions?applianceId=` still answers both rows with `packActive: false`, the tenant export still contains them, and no row of any table was deleted

### REF-01-AC5: site rule and cross-organization isolation (negative)
- **Given** Lena Hart, administrator of Plant 2 only, an Alpha appliance at Plant 1, and a Bravo administrator
- **When** Lena sends a site-scope switch for Plant 1, and the Bravo administrator calls `GET /refrigerant/appliances/{Alpha appliance}/summary` and `GET /refrigerant/transactions/{Alpha transaction id}`
- **Then** Lena gets 403 (nothing written, one `security.access_denied` row from the pipeline); the Bravo calls get 404 with the same body as an unknown id; negative controls NC1 (Ines at Plant 1 switches, 200) and NC2 (a Bravo user reads a Bravo appliance, 200)

### REF-01-AC6: concurrency and replay
- **Given** the pack off and two administrators with `configuration.edit` at Plant 1
- **When** both send the same switch-on at the same time (different operation ids), and one of them resends it five times
- **Then** the advisory lock and the unique open-row index leave ONE switch row and ONE `pack_switch.changed` row; the second request sees the state already on and writes nothing; the five resends are 200 with no new row

## Deferred

Counsel's wording of the notice text and the three release gates are owed human checks (the file ships `contentStatus: unverified`). The behaviours that rounds R2 to R7 turn on are added to `turns_on` by those rounds.
