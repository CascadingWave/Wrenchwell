---
id: FLT-08
title: "Applicability notice shown on switch-on and on the Fleet screens, confirmation logged"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-08 (F4-A); grounding G1 (FLT-08); CORE PLT-12, PLT-37; SAF-12 (model)"
tag: REUSE
decisions: ["FLD7", "Run 13 Addendum FL1", "Run 13 Addendum FL14", "Run 13 Addendum FL26", "Run 13 Addendum FL30", "PEN-52", "SAF-12 (Run 12 S4)"]
owner-overlap: "PLT-12 (pack switch), PLT-37 (pack content as data), SAF-12 (shared notice component and confirmation), FLT-50 (vehicle file screen, R4, reuses the same route component), FLT-09 (content status)"
screens: ["Packs (existing admin screen)", "Fleet applicability notice (lazy route fleet/notice, existing ww-pack-notice component)"]
components: ["NoticesPackHandler", "PackNoticeService", "ww-pack-notice", "fleet.pack.json (notices item fleet_applicability)"]
---

# FLT-08 - Applicability notice shown on switch-on and on the Fleet screens, confirmation logged

## Requirement

**Applicability notice.** When an administrator turns the pack on, and on the vehicle file screen, the product shows a notice. It lists the exclusions and exceptions the source states: Part 396 does not apply to covered farm vehicles or pipeline welding trucks; the 396.3(b) records duty has an exception for a private motor carrier of passengers (nonbusiness); the 396.11(a) report duty does not apply to a private motor carrier of passengers (nonbusiness), a driveaway-towaway operation, or a motor carrier operating only one commercial motor vehicle; driveaway-towaway has its own rule (396.15). The notice says Wrenchwell records information and does not decide applicability. The text is pack content (PLT-37) with version, citation and effective date. Extension point: PLT-12, PLT-37. **Acceptance:** Given the pack is switched on, when the admin confirms, then the notice is shown and the confirmation is logged with user and time.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.1(c), (d); 396.3(b) lead-in; 396.11(a)(5); 396.15(a); CORE PLT-12, PLT-37; SME:TB, WF

Open question (F4 file): Exact wording is for counsel

## Grounding

Tag: REUSE. Notices are pack content with a loader handler, an in-force-by-date reader, a logged confirmation that the switch-on requires, and a generic notice component. NET-NEW is data (one notice item in the Fleet pack file) and one route that hosts the existing component. REUSE: `notices` key and handler, `PackNoticeService`, `POST /packs/{id}/notices/confirm`, `ww-pack-notice`. NET-NEW: the item, the host route, the strings move.

- Handler and item shape: `NoticesPackHandler` Key `notices` at `Modules.Config/PackNotices.cs:22`; `NoticeItem` (code, `family_pack_code` equals the file's pack, version, `text_status`, statements with `counsel_to_confirm`) in `Packs.Contracts/PackManifestValidation.cs`; citation and `effective_from` required (`CitedKeys` line 33, `required: key == "notices"` line 152).
- In force at the site's local date and logged confirmation: `PackNoticeService.InForce`, `ConfirmAsync` (`PackNotices.cs:~83-150`), audit `config.packnotice.confirmed` (`docs/audit/event-catalog.md:1025`); switch-on needs the confirmation and writes `notice_confirmations` in `pack_switch.changed` (`PackSwitchService.cs:75-80,143`); stale version is 422 `notice_version_stale`.
- Routes `GET /packs/notices?siteId=`, `GET /packs/active?siteId=`, `POST /packs/{id}/notices/confirm` at `Api/Endpoints/ConfigEndpoints.cs:89-94`, `configuration.edit`.
- UI: `frontend/src/app/features/safety/pack-notice.ts` (`ww-pack-notice`, input `noticeCode`, route `data.noticeCode` `safety.routes.ts:24`); Packs admin screen shows the notice before switch-on (`features/config/packs.ts:37,212`).
- Platform pack row `fleet` already exists: `Wrenchwell.Data/Seed/system-seed.json:19`.

F4- findings:
- F4-FLT-08-1: the "vehicle file screen" does not exist (FLT-50, R4 builds it). R1 hosts the notice on a Fleet route `fleet/notice` and the Fleet vehicle list; R4 reuses the same component with the same `noticeCode`.
- F4-FLT-08-2: the loader tripwire catches only `\b\d{2}\s*CFR\b` and `1910.` outside `citation` (`PackManifestValidation.cs:41-43,587`), so a statement that says "396.11(a)" would pass today. FLT-10 widens the tripwire (FL14); the Fleet statements are written in plain words and the paragraph numbers live only in the `citation` property.
- F4-FLT-08-3: the notice strings live in `core/strings/safety.ts:17-34` (`saf.notice`) and are generic ("Applicability notice"); they move to a shared strings file that both families import, so Safety text is unchanged.

## Design

- Data: one `notices` item `fleet_applicability` in `Wrenchwell.Packs.Content/fleet/fleet.pack.json` (pack code `fleet`, content version 1.0.1 for R1): `family_pack_code: "fleet"`, `version: 1`, `effective_from: "2027-01-15"`, `text_status: "placeholder"`, `citation` = the paragraph list (396.1(c), (d); 396.3(b); 396.11(a); 396.15(a)). Five statements, each `counsel_to_confirm: true`, written without paragraph numbers: (1) covered farm vehicles and pipeline welding trucks are outside the rules; (2) the records duty has an exception for a private motor carrier of passengers (nonbusiness); (3) the report duty has exceptions for a private motor carrier of passengers (nonbusiness), a driveaway-towaway operation, and a carrier operating only one commercial motor vehicle; (4) driveaway-towaway has its own rule; (5) "Wrenchwell records information and does not decide applicability."
- Route: lazy `fleet.routes.ts`, child `notice` with `data: { noticeCode: 'fleet_applicability' }`, `needs('assets.view')`; link "Applicability notice" in the Fleet vehicle list header. Strings in `core/strings/fleet.ts`; shared notice strings in `core/strings/pack-notice.ts` (Safety re-exports them).
- Switch-on and confirmation: unchanged routes and permission (`configuration.edit`, per site). A confirmation names `{code, version}`; a version that is not the one in force at the site's local date is 422 `notice_version_stale`; a missing confirmation is 422 `notice_confirmation_required`.
- Audit: `config.packnotice.confirmed` and `pack_switch.changed` (notice confirmations, content version) in the caller's transaction. Retention: none new (the switch row is retained as built). RS: audit (confirmation is the record that the customer, not the product, decided applicability); isolation (switch rows are tenant data; notice text is platform data gated by the switch).
- The product never says "compliant": notice text and every Fleet string are checked by a structural test (see FLT-10-AC3).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the customer decides applicability with counsel; the logged confirmation is the proof that it was shown and accepted [INF].
- Terrence Boudreaux [SME]: a one-truck carrier or a driveaway operation will read the notice first; the exclusions must be findable again on the vehicle screens, not only at switch-on [INF, U].

## Acceptance

### FLT-08-AC1: notice shown and confirmation logged (source acceptance)
- **Given** organization Alpha, site Depot North (America/Chicago), pack `fleet` off, and Dana Whitfield with `configuration.edit` at Depot North
- **When** on 2027-02-01 at 10:15 Chicago time Dana opens Packs, reads notice `fleet_applicability` version 1 (five statements, each marked "counsel to confirm") and switches the pack on with reason "Depot North runs 14 trucks and 20 trailers" and the confirmation `{fleet_applicability, 1}`
- **Then** the pack is on for Depot North, one `config.packnotice.confirmed` row names Dana, the code, version 1 and the time, and `pack_switch.changed` carries `notice_confirmations = [{fleet_applicability, 1}]`

### FLT-08-AC2: no confirmation, stale version (negative)
- **Given** the pack off at Depot North, notice version 1 in force, and a version 2 with `effective_from` 2027-03-01
- **When** Dana switches on without a confirmation, and later on 2027-03-02 sends the confirmation `{fleet_applicability, 1}`
- **Then** the first answers 422 `notice_confirmation_required`, the second 422 `notice_version_stale` with the version in force (2), and no `app.pack_switch` row and no `config.packnotice.confirmed` row is written for either

### FLT-08-AC3: the same notice on the Fleet screens, in force by the site's local date
- **Given** the pack on at Depot North and version 2 effective 2027-03-01
- **When** Hannah Pruitt opens `fleet/notice` at 2027-02-28 23:30 Chicago time (already 2027-03-01 05:30 UTC) and again at 2027-03-01 00:05 Chicago time
- **Then** the first view shows version 1 and the second version 2; both show the five statements and the line "Wrenchwell records information and does not decide applicability."; the route has `data.noticeCode` and the notice text contains no paragraph number and not the word "compliant"

### FLT-08-AC4: isolation with negative control
- **Given** Alpha's switch on and an administrator of organization Bravo; Bravo has no fleet switch
- **When** Bravo's administrator calls `POST /packs/{id}/notices/confirm` for Alpha's site id, and `GET /packs/active?siteId=<Alpha site>`
- **Then** both answer 404 with the unknown-site body and Bravo sees no Alpha row; a user of Alpha who holds `configuration.edit` only at Depot South gets the same 404 for Depot North; negative control NC1 (Dana lists, sees her own confirmation) and NC2 (Dana confirms, 200)

### FLT-08-AC5: audit in the same transaction, idempotent load
- **Given** a failing audit writer in the test host, and later the same pack file loaded twice
- **When** Dana switches on, and `load-packs` runs twice with the same version and hash
- **Then** with the failing writer no switch row and no confirmation row remain (rolled back together); the second load is a no-op and writes no second notice item

## Deferred

The "vehicle file screen" host is built by FLT-50 in R4 (`vehicle` packet and file screen); R1 builds the route and component it will reuse. Counsel's exact wording is an owed human check (FL30); the notice ships with `text_status: placeholder` and `counsel_to_confirm` on every statement.
