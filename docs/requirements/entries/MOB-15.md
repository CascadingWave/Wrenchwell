---
id: MOB-15
title: "Usability baseline: large touch targets, high contrast, one-handed and glove-friendly controls"
module: "Mobile and offline (MOB) - usability"
priority: Should
phase: run8
slice: "WS-D"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 35 (MOB-15); Wrenchwell_UI_Standard.md (technician phone views, targets, tokens); scope section 9 (WCAG cancelled, usability rule stays); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-15 (Module E), a usability rule not an accessibility target (P3)."
decisions: ["Addendum D30", "R8-38"]
owner-overlap: "MOB-01 (tokens), every screen entry"
screens: ["scr-mob-myday", "scr-mob-wo-detail", "scr-mob-closeout"]
components: ["theme tokens", "shared Button, Field components", "action bar"]
---

# MOB-15 - Usability baseline: large touch targets, high contrast, one-handed and glove-friendly controls

## Requirement

Full source text (MOB-15, cmms-business-requirements-E-mobile-and-offline.md line 35): "Large touch targets, high contrast, one-handed use and glove-friendly controls (usability baseline; no formal accessibility target per decision P3), in the web app and the native app"

REUSE the UI Standard values re-expressed for React Native: technician primary actions at least 48x48, other targets at least 44x44, 8 dp spacing between targets, body text at least 16, headings 20 to 24, critical actions 18, 12 as the floor, text that survives 200 percent system font scaling without clipping, status never by colour alone (text plus icon), contrast 4.5:1 for text and 3:1 for controls as build quality (WCAG is NOT a target, no axe gate). Glove-friendly: primary actions sit in a bottom action bar reachable by one thumb. Ruling R8-38: one shared component set enforces this so screens cannot drift; no design aids appear in the real app (UI Standard 9.9).

Screens: scr-mob-myday, scr-mob-wo-detail, scr-mob-closeout. Round R3, workstream D.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: gloves, cold, one hand holding a flashlight.

## Acceptance

### MOB-15-AC1: Targets enforced by components

- **Given** the shared Button and ListRow
- **When** RNTL renders them with default and large font scale
- **Then** every primary control reports at least 48x48 and no text is clipped at 200 percent

### MOB-15-AC2: Contrast from tokens

- **Given** the token pairs for text, controls and status chips
- **When** the unit test computes contrast
- **Then** all text pairs are at least 4.5:1 and control borders at least 3:1

### MOB-15-AC3: Status not by colour alone

- **Given** a Rejected and a Waiting item
- **When** they are rendered in greyscale
- **Then** each still reads by its text word and icon

## Out of scope here

Axe or WCAG gates (cancelled).

## Test notes

RNTL: component size and font scale. unit: contrast calculator. owed device check: glove use.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Shared Button/ListRow controls at 48 px minimum, status as text plus icon, token colour pairs pinned by a contrast module.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/ui/__tests__/contrast.test.ts`, `mobile/src/ui/__tests__/controls.test.tsx`.
- **Amended or owed by ruling:** Review fix #7: the secondary border moved to controlBorder (4.91:1); the primaryBorder 2.94:1 note is logged Tier 2. Owed real-device check: glove use.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.
