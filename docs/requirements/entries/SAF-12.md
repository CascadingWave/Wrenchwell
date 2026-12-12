---
id: SAF-12
title: "Applicability notice at pack switch-on and on every lockout screen"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-12 (F1-A); analysis L7; grounding G1 (SAF-12)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S3", "Run 12 Addendum S4", "Run 12 Addendum S30", "F1 SFD4", "PEN-52", "PLT-12"]
owner-overlap: "PLT-12 (pack switch, Closed), PEN-52 (switch-off block), SAF-13 (per family), SAF-14 (notice is versioned pack data), SAF-16 (first lockout screens)"
screens: ["Packs (existing admin screen, extended)", "Pack notice component on procedure list, detail and print page"]
components: ["ww-pack-notice"]
---

# SAF-12 - Applicability notice at pack switch-on and on every lockout screen

## Requirement

**Applicability notice.** When an administrator turns the pack on, and on every lockout/tagout screen, the product shows a notice. The notice lists the scope exclusions of the energy control rule (construction and agriculture; maritime parts; electric utility installations; electrical hazards covered by subpart S; oil and gas well drilling and servicing), states that normal production operations are outside it unless a guard is removed or bypassed or a body part enters the danger zone, and states that Wrenchwell records information and does not certify compliance or decide applicability. The notice text is pack content (PLT-37) with version, citation and effective date. Extension point: PLT-12, PLT-37. **Acceptance:** Given the pack is switched on, when the admin confirms, then the notice is shown and the confirmation is logged with user and time.

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(a)(1)(ii)(A) to (E), (a)(2)(ii); analysis L7; SME:WF

Open question (F1 file): Exact notice wording is for counsel

## Grounding

Tag: PARTIAL. REUSE: pack switch with required reason, audit row with user and time, observer hook at switch-on, pack content version with citation and effective date. NET-NEW: the notice content (text, version, citation, effective date), the confirmation step that logs the notice version, the notice component on pack screens.

- Switch service: `BE/Wrenchwell.Modules.Config/PackSwitchService.cs:48` `SetAsync`; reason required `:53` ("Give a reason for the change."); audit `:100` `pack_switch.changed`; observers run at switch-on `:107`.
- Request body has no notice field: `Config.Contracts/ConfigContracts.cs:242` `SetPackSwitch(Scope, SiteId, State, Reason)`.
- Route `POST /packs/{id}/switch` `.Requires(Areas.Configuration, Actions.Edit)` `BE/Wrenchwell.Api/Endpoints/ConfigEndpoints.cs:89-90`; `GET /packs/content` `:91`.
- UI confirm dialog is reason only: `frontend/src/app/features/config/packs.ts:154-171`; an existing banner pattern `data-testid="regulated-notice"` `packs.ts:65` is the AM-05 password-aging text (hard-coded in `core/strings/config.ts:113-114`) and must not be reused for pack text.
- Manifest has no `notices` key: `Modules.Retention/PackContentMaterializer.cs:39-85`, `SystemSeeder.Packs.cs:23-58`.

SAF findings for this row:
- SAF-12a: F1 says the notice shows "on every lockout/tagout screen"; no lockout screen exists yet, so that half has no host until SAF-16 (this round) and the R5 lockout record.
- SAF-12b: F1 calls the text "pack content (PLT-37)"; the Safety pack ships structure only (S1, S4), so the shipped text is a placeholder and the F1 exclusions as data marked "counsel to confirm"; counsel or the licensee supplies the wording (F1 open question).

## Design

Data: a manifest key `notices` (defined in SAF-14): `{code, family_pack_code, version, effective_from, citation, text_status (placeholder | supplied), body, statements[{code, text, counsel_to_confirm}]}`. Stored in `platform.pack_content_version.content` (no new table). The shipped notice for `safety_energy_control` carries `body` = "Notice text supplied by the licensee or counsel." (placeholder), the five scope exclusions of F1 as `statements` (`excl_construction_agriculture`, `excl_maritime`, `excl_electric_utility`, `excl_subpart_s_electrical`, `excl_oil_gas_drilling`), `normal_production_outside` and `records_not_certify` ("Wrenchwell records information and does not certify compliance or decide applicability"), each `counsel_to_confirm: true`, citation "29 CFR 1910.147(a)(1)(ii)(A) to (E), (a)(2)(ii); counsel to confirm". A licensee or counsel supplies real wording through a signed content version (SAF-14, S2); the version with the latest `effective_from` not after today in the site time zone is in force.

Service and API (Config module):
- `SetPackSwitch` gains `NoticeConfirmations: [{code, version}]`. On switch-on, `PackSwitchService.SetAsync` resolves the notices in force for the pack and refuses unless every one is confirmed at its current version: 422 `notice_confirmation_required` "Confirm the applicability notice (version 1) before turning this pack on." or 422 `notice_version_stale` "The notice changed to version 2. Read and confirm version 2." Order of checks: PEN-52 blockers (switch-off only), notice, reason. Switch-off needs no notice.
- The confirmation list (code, version, user, time) goes into the new_value of the existing `pack_switch.changed` audit row, same transaction. The user and time are already on the row.
- `GET /packs/notices?siteId=` (`.SignedIn()`): returns the notices in force for the packs on at that site; an unknown site or a pack that is off answers 404 with the unknown-pack body. Used by the component.
- `POST /packs/{id}/notices/confirm` (`configuration.edit`): re-confirmation when a later notice version takes effect for a pack already on; writes `config.packnotice.confirmed`. The Packs screen shows "Notice version 2 effective 2027-02-01: confirm" until done. It never blocks use of the pack.
- Component `ww-pack-notice` (lazy, in the `safety` route family, strings in `core/strings/safety.ts`): renders body, statements, version, citation, effective date; every route under `safety/lockout` and `safety/procedures` carries `data.noticeCode`. A structural test fails a route in that family without it.
- Wording guard (structural): shipped notice and screen strings never contain "compliant", "complies", "certified compliant"; the product "records" and "reminds".

Audit (same transaction): `pack_switch.changed` (extended payload), `config.packnotice.confirmed`. Retention: no new record type (the switch row and audit are already registered). Protected attributes: notice text and version are pack data; changed only by a content version, never by rule or AI. RS: compliance wording, audit, signatures of the confirming person (the confirmation is a logged act, not a signature).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the notice must never claim compliance or decide applicability; shipped text stays minimal and every exclusion is marked for counsel.
- Priya Nair [SME]: the confirmation must be provable later: who, when, which version, in the same audit row as the switch.

## Acceptance

### SAF-12-AC1: notice shown and confirmation logged (source acceptance)
- **Given** organization Alpha, administrator Dana Whitfield with `configuration.edit` at Plant 1 (America/Chicago), pack `safety_energy_control` content version 1 in force with notice `energy_control_applicability` version 1 (effective 2027-01-01)
- **When** Dana sends `POST /packs/{id}/switch` on 2027-02-01 09:15 with state on, site Plant 1, reason "Plant 1 runs lockout on presses", `noticeConfirmations` [{code energy_control_applicability, version 1}]
- **Then** the response is 200, the switch is on for Plant 1, and the `pack_switch.changed` audit row carries Dana's user id, the time 2027-02-01T15:15Z, and the confirmed notice code and version 1; `GET /packs/notices?siteId=<Plant 1>` returns the notice with its five exclusions and citation

### SAF-12-AC2: switch-on without confirmation is refused (negative)
- **Given** the same pack off at Plant 2
- **When** Dana sends the switch-on with no `noticeConfirmations`, and then with version 0
- **Then** both answer 422; the first with code `notice_confirmation_required` and text "Confirm the applicability notice (version 1) before turning this pack on.", the second with `notice_version_stale`; the switch stays off, and no `pack_switch.changed` row exists for Plant 2

### SAF-12-AC3: notice on every lockout screen
- **Given** the pack on at Plant 1 and notice version 1 in force
- **When** a user opens the procedure list, a procedure detail and its print page
- **Then** each renders `ww-pack-notice` with "version 1" and the citation; with the pack off at Plant 2 the notice endpoint answers 404 and the component renders nothing; a route added under `safety/procedures` without `noticeCode` fails the structural test

### SAF-12-AC4: audit in the same transaction
- **Given** a switch-on request with a valid confirmation and the audit writer forced to fail
- **When** the request runs
- **Then** the request fails and no `app.pack_switch` row changed (the failure rolls back the switch); on success exactly one `pack_switch.changed` row exists

### SAF-12-AC5: isolation with negative control
- **Given** the notice of Alpha's pack content, an administrator of organization Bravo and an Alpha user with no access to Plant 2
- **When** Bravo's administrator calls `POST /packs/{id}/notices/confirm` for Alpha's switch id, and the Alpha user calls `GET /packs/notices?siteId=<Plant 2>`
- **Then** both get 404 with the same body as an unknown id and see no row; negative controls NC1 (Alpha administrator confirms, 200) and NC2 (Alpha user at Plant 1 reads the notice, 200) pass

### SAF-12-AC6: new version needs re-confirmation, never blocks
- **Given** pack on at Plant 1 since 2027-02-01 and a content version 2 with notice version 2 effective 2027-06-01
- **When** the Packs screen loads on 2027-06-02 and Dana confirms
- **Then** before confirming the screen shows "Notice version 2 effective 2027-06-01: confirm" and procedures still open; after confirming one `config.packnotice.confirmed` row names version 2

## Deferred

- The notice on the R5 per-job lockout screens: the component and the structural route test are built here; R5 adds its routes under `safety/lockout`.
- Final notice wording: counsel (open question 12 in F1 section 7, ruling S30). Owed human check.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: counsel review of the notice wording and exclusions (S4, S30). The orchestrator closes after merge.
