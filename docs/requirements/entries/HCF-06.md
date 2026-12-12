---
id: HCF-06
title: "Applicability notice"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-06 (REG [V] 482.41 lead-in, (b)(2), (b)(3), (c)(2); SME:WF; LENS); grounding G1 (HCF-06); Run 13b Addendum HR1, HR27"
tag: REUSE
decisions: ["HR1", "HR27", "S4", "RR4", "PEN-52"]
owner-overlap: "HCF-07 (content version shown), HCF-47 (notice text on packet and report titles, R3/R4), HCF-51 (switch-off blocker, R3)"
screens: ["Healthcare landing and notice (healthcare/notice, new lazy route)", "Packs admin (admin/config/packs, notice dialog, as built)"]
components: ["notices manifest item healthcare_applicability", "PackNoticeService and PackSwitchService (as built)", "ww-pack-notice (as built)", "healthcare.routes.ts (new lazy parent, data.noticeCode)"]
---

# HCF-06 - Applicability notice

## Requirement

When an administrator turns the pack on, and on the pack's landing page, the product shows a notice: the pack is built from 42 CFR 482.41 (Medicare hospital condition of participation, physical environment); other facility types were not collected; the Life Safety Code does not apply where CMS finds a State code adequate; CMS may waive provisions for hardship; applicability is for the customer's counsel or life-safety officer. Confirming the notice writes who, when and notice version to the audit log. The notice is content (HCF-07), not code.

Priority (F6): Must (Pack-1). Source (F6): REG [V] 482.41 lead-in, (b)(2), (b)(3), (c)(2); SME:WF; LENS.

## Grounding

Tag: REUSE (mechanism, audit, screen). Net-new: the notice content and one lazy route.
- Manifest key `notices`, handler in `Modules.Config/PackNotices.cs:20-29`; item shape validated in `Packs.Contracts/PackManifestValidation.cs` (code, family_pack_code, version, text_status, statements with `counsel_to_confirm`, group `statement|not_read`, optional `turns_on`).
- Switch-on needs every notice in force confirmed (422 `notice_confirmation_required`, `notice_version_stale`); audit `config.packnotice.confirmed` and `pack_switch.changed` carrying `notice_confirmations[{code,version}]`, pinned `content_version_id`, reason, actor, time (`Modules.Config/PackSwitchService.cs`). The F6 acceptance "who, when, notice version in the audit log" is therefore built.
- Routes `GET /packs/notices`, `POST /packs/{id}/notices/confirm`, `GET /packs/active` (`Api/Endpoints/ConfigEndpoints.cs:92-97`); frontend `features/safety/pack-notice.ts`; host pattern `features/refrigerant/refrigerant-pages.ts:81`.
- Seed code is `healthcare` (`Wrenchwell.Data/Seed/system-seed.json:21`), not "healthcare facilities" (HR1). No `healthcare/` content folder and no Healthcare route exist yet (verified: folders are fleet, hvac_refrigerant, safety).
- Gap: content only, plus the lazy route `features/healthcare/healthcare.routes.ts` as its own parent (the initial bundle is at budget).

## Design

- Content (`Wrenchwell.Packs.Content/healthcare/healthcare.pack.json`): notice `healthcare_applicability` v1, `text_status: placeholder`, `family_pack_code: healthcare`. Six statements, each `counsel_to_confirm: true`: built from the hospital physical-environment condition; other facility types not collected (a `not_read` statement asks which types the customer runs); State-code exception; hardship waiver; applicability is for counsel or the life-safety officer; accreditation and State licensure are not covered. Section references only inside a `citation` property (HR1). Wording avoids "compliant", "complies", "compliance status", "passed survey", even negated (HR27).
- `turns_on[{code,label}]` lists every behavior the switch turns on; later rounds append items (read from the newest content version in force, so no re-confirmation).
- No table, no endpoint, no migration. `PackNoticeService` untouched.
- Pack off: Healthcare creation answers 409 `pack_not_active`; the landing route and menu entry hide.
- Audit: reused `config.packnotice.confirmed`, `pack_switch.changed`. Permission: `configuration.edit` (as built). Tenant isolation as built (RLS; a foreign switch or pack row id answers 404).

## Acceptance

### HCF-06-AC1: switch-on requires the notice; audit names who, when, version
- **Given** organization Alpha, pack `healthcare` off at Plant 1, and Ines Okafor with `configuration.edit` at Plant 1
- **When** she posts `POST /packs/{id}/switch` `{scope: site, state: on, reason: "Hospital wing live"}` without confirmation, then with `noticeConfirmations [{code: healthcare_applicability, version: 1}]`
- **Then** the first is 422 `notice_confirmation_required` and writes nothing; the second succeeds and writes one `pack_switch.changed` row naming Ines, the DB time, the reason, the pinned content version and notice version 1, plus one `config.packnotice.confirmed` row

### HCF-06-AC2: notice text and statement flags
- **Given** the pack content loaded
- **When** `GET /packs/notices?siteId=Plant1` is called
- **Then** the item `healthcare_applicability` has six statements all `counsel_to_confirm: true`, one `not_read` statement on facility types, a non-empty `turns_on` list, and no statement contains "compliant", "complies", "compliance status" or "passed survey"

### HCF-06-AC3: landing page shows the notice; pack off hides it
- **Given** the pack on at Plant 1
- **When** a user opens `healthcare/notice`, then the pack is switched off and a Healthcare create is attempted
- **Then** the shared `ww-pack-notice` rendered the six statements and the behaviour list; after switch-off the menu entry is not offered and the create is 409 `pack_not_active`

### HCF-06-AC4: a newer notice never blocks a running pack (edge)
- **Given** the pack on with notice v1 confirmed and a later content version carrying notice v2
- **When** a user opens any Healthcare screen
- **Then** the screen works; the notice shows v2 with a prompt to confirm; no record is blocked

### HCF-06-AC5: cross-organization and site role control (negative)
- **Given** Lena Hart, administrator of Plant 2 only, and a Bravo administrator
- **When** Lena sends a site-scope switch for Plant 1, and Bravo calls `POST /packs/{Alpha pack row id}/notices/confirm`
- **Then** Lena gets 403 with one `security.access_denied` row and nothing written; Bravo gets 404 with the same body as an unknown id; control: Ines (Plant 1) confirms, 200

### HCF-06-AC6: replay and concurrency
- **Given** two administrators at Plant 1
- **When** both confirm the same notice version at the same moment and one resends it three times
- **Then** one `config.packnotice.confirmed` row exists per person and version; resends return 200 with no new row

## Deferred

Counsel wording of the notice text (file ships `contentStatus: unverified`); the facility-type question (F6 open question 1).

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs.
