---
id: WOM-29
title: "Separation of duties: the verifier cannot be the person who did the work"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-29; cmms-business-requirements.md line 91; Architecture Addendum v1 D10; round R6"
parent: "WOM-28. Row: 'For safety-critical types, the verifier cannot be the person who completed the work.'"
decisions: ["D2a", "PD3", "D10", "CG-20"]
owner-overlap: "WOM-28 owns the verification flow; WOM-29 owns the rule that refuses a verifier who did the work; PLT-17 delegation is constrained by it"
screens: ["scr-wom-verify", "scr-wom-detail"]
components: []
---

# WOM-29 - Separation of duties

## Requirement

Source row text (grounding_B1.md, WOM-29): "For safety-critical types, the verifier cannot be the person who completed the work. This enforces WOM-28 and applies regardless of delegation or shift size; the one-person-shift fallback in WOM-28 (remote verification by the on-call supervisor) is the only alternative." Priority Must, phase 1a, evidence SME:WF; PR03 3.2 (raised from Should; D2a approved).

Reuse status: NET-NEW rule inside the work order service, built once and tested twice (with WOM-28; grounding_B1 section 3 item 6). REUSE the separation-of-duties precedent in `Modules.Assets/TransferService.cs:289` (delegation) and the permission engine (`EffectiveAccess`, `AccessContracts.cs:60-84`). Decision (D10, RS roles and audit): the verifier cannot be the person who completed the work, nor the order creator, unless a configured exception applies and is audited; the check compares user identity including delegations (a delegate acting for the completer counts as the completer). A supervisor who helped (has a time entry or an assignment on the order) is not independent either; the rule excludes anyone with a time entry on the order.

Screens: refusal and reason text on scr-wom-verify; the verifier field on scr-wom-detail. Permission area: work_orders (verify). Audit events: workorders.workorder.verification_refused (attempts that fail the rule) and workorders.workorder.verified.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a second account for the same person or a shared login defeats the rule; pair with unique-user controls. A supervisor who helped with the repair is also not independent [V grounding_B1 WOM-29].
- Terrence Boudreaux [INF]: the sign-off role differs by asset risk (D2a).
- Priya Nair [INF]: the refusal message must not reveal who else could verify.
- Whether the same human holding two accounts can be detected is [U]; the entry relies on the platform unique-user controls.

## Acceptance

### WOM-29-AC1: Completer cannot verify

- **Given** a safety-critical order completed by technician A who also holds the verify permission
- **When** A attempts to verify
- **Then** the action is refused (409 with code, UI shows 'A different person must verify'), the order stays Completed, and workorders.workorder.verification_refused is audited

### WOM-29-AC2: Delegation does not help

- **Given** A delegated their authority to B (PLT-17) and B did the repair
- **When** B, or A acting through the delegation, tries to verify
- **Then** both are refused, and a delegate without the matching qualification is refused with the qualification named

### WOM-29-AC3: Fallback is the only alternative (SME edge)

- **Given** a team of one and no verifier on shift
- **When** the on-call supervisor (not on the order) verifies remotely with method recorded
- **Then** the verification is accepted and labelled 'remote verification'; a supervisor who logged time on the order is refused as not independent

### WOM-29-AC4: Permission and isolation (negative)

- **Given** a user with only view permission and a user of organization B
- **When** each calls the verify route
- **Then** the first gets 403, organization B gets 404, and the bulk list action (WOM-37) can never sign, verify or close a safety-critical order

### WOM-29-AC5: Phone, 320 px

- **Given** a refused verifier on a 320 px screen
- **When** the refusal shows
- **Then** the message appears at the top of scr-wom-verify without sideways scroll, names the rule in one sentence, and offers a link back to the order

## Out of scope here

Detecting duplicate accounts of one person, the on-call roster, signature mechanics.

## Open questions

- The configured exception for creator-as-verifier: lean off by default; if enabled it is audited (RS).

## Test notes

backend: rule matrix including delegation and time-entry exclusion. api: 403/404/409. isolation: shares closeout classes. e2e (@phone): refusal message.
