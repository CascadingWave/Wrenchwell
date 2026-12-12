---
id: PLT-12
title: "Pack switches per organization or site"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["D9", "A9"]
owner-overlap: "Owner. WOM-52 is the product-level reference; PLT-37 holds pack content."
screens: ["ref-plt-pack-switches", "ref-plt-pack-content"]
components: []
---

# PLT-12 - Pack switches per organization or site

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: DEC D9; SME:WF; open question: none):

> **Pack switches** per organization or site: Safety, Food, Regulated records, Fleet, HVAC and refrigerant, Healthcare (D9, WOM-52)

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: turning a pack off must hide content but never delete the records created under it; they remain exportable [V spec ref-plt-pack-switches; SME].
- Priya Nair: Regulated records pack drives password aging and re-authentication behaviours (D12), default modern guidance otherwise [V Consult_Priya_Nair s7].

## Acceptance

### PLT-12-AC1: Organization switch cascades to sites

- **Given** the Food pack switched on for the organization, no site override
- **When** a user opens a site
- **Then** the pack is active at every site

### PLT-12-AC2: Site override wins

- **Given** the pack on at organization level and a site override set off
- **When** that site is viewed
- **Then** the pack is off for that site only and other sites are unchanged

### PLT-12-AC3: Switch off keeps records

- **Given** records created under a pack, then the pack is turned off with a reason
- **When** an admin searches and exports
- **Then** pack content is hidden, the records are kept and still exported; the change is audited with the reason; switching without a reason is refused

### PLT-12-AC4: Regulated records notice

- **Given** the Regulated records pack is turned on
- **When** the switch screen is shown
- **Then** it states that password aging and re-authentication behaviours become active, and the aging policy takes effect

### PLT-12-AC5: Empty pack content (edge)

- **Given** a pack with no content installed in this release
- **When** its content page opens
- **Then** it shows 'no content installed', not an error

### PLT-12-AC6: Cross-organization (negative)

- **Given** organization A's admin
- **When** they change B's pack switches by id
- **Then** 404, nothing changes

## Out of scope here

Pack content itself (inspection templates, clocks) for non-core packs; healthcare content.

## Open questions

- Whether pack switches are permission-gated to a specific role or to all administrators.

## Test notes

api: switch resolution and audit. e2e: switch screen. backend: effective-pack resolver unit tests.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence PackSwitchTests.PLT12_AC1_AC2_GivenOrganizationOnAndOneSiteOff_WhenViewed_ThenOnlyThatSiteIsOff
- AC2: evidence PackSwitchTests.PLT12_AC1_AC2_GivenOrganizationOnAndOneSiteOff_WhenViewed_ThenOnlyThatSiteIsOff
- AC3: evidence PackSwitchTests.PLT12_AC3_GivenPackTurnedOff_WhenAudited_ThenReasonKeptHistoryKeptAndNoReasonRefused
- AC4: evidence R6dSecurityTests.PLT12_AC4_GivenRegulatedRecordsPackOn_WhenPasswordAged_ThenChangeRequiredAndReauthenticationWithNewPassword; config.spec.ts: 'shows the Regulated records notice only when that pack is on (PLT-12 AC4)'
- AC5: evidence PackSwitchTests.PLT12_AC5_GivenPackWithoutContent_WhenContentOpens_ThenEmptyNotError; config.spec.ts: 'a pack without versions shows "No content installed", not an error (PLT-12 AC5)'
- AC6: evidence PackSwitchTests.PLT12_AC6_GivenOrganizationBSite_WhenAdminASwitches_Then404

## Run 9 amendment (AM-09)

Amended 2026-11-15 by AM-09 (Run 9 round R7; D25: additive, the Run 1 acceptance above is unchanged and this entry stays Closed for the Run 1
build). The requirement now reads: switching a pack off or changing it never deletes or hides retained records. While open permits, open
regulated clocks, pending signatures or open holds exist under the pack, the switch-off is blocked until each is closed or reassigned; the
message lists them; the change is logged with who and why. The build is PEN-52 (the `IPackSwitchBlocker` set, the 409 `pack_switch_blocked`
answer with counts and items, the preview `GET /packs/{id}/switch-blockers`, the `config.pack_switch.blocked` event and the catalog row of
`pack_switch.changed`).

- AM-09-AC1 (the product refuses a switch-off while pending signatures or holds are open): evidence R7PackSwitchTests.AM09_AC1_GivenPendingSignatureAndHold_WhenSwitchedOff_Then409ListsBoth
- AM-09-AC2 (the documents say it): evidence Run9RoundR7Tests.AM09_AC2_GivenDocs_WhenRead_ThenBlockWordingApplied (negative control: the old row text fails)
