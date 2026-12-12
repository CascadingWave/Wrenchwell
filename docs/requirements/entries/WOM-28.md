---
id: WOM-28
title: "Completed, verification and Closed, with separate verifier for safety-critical work"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-28; cmms-business-requirements.md line 90; Architecture Addendum v1 D9, D10; round R6"
parent: "Row WOM-28. Open-question cell: D2 and D2a approved; one-person-shift ruling accepted (PD3)."
decisions: ["D2", "D2a", "PD3", "D9", "D10", "A9"]
owner-overlap: "WOM-28 owns Completed, verification and Closed; WOM-29 enforces the separation rule; WOM-25 and WOM-51 own the signature component; WOM-47 triggers verification for out-of-service work"
screens: ["scr-wom-closeout", "scr-wom-verify", "scr-sig-dialog", "scr-wom-detail"]
components: []
---

# WOM-28 - Completion, verification and close

## Requirement

Source row text (grounding_B1.md, WOM-28): "Technician marks Completed. A verification step precedes Closed (locked), set by criticality per D2a. Safety-critical types and any work that took equipment out of service require verification by a different user holding the permitted role (return-to-service sign-off). Low-risk assets let the repairing technician self-certify (D2a). Other types: optional, configurable per type. Sign-off count: safety-critical = 2 signatures (completer and a separate verifier); low-risk = 1 (the completer certifies); routine = 1 (the completer). One-person shift (accepted by the Orchestrator 2026-10-31, PD3): safety-critical work needs a separate verifier; if none is on shift, the on-call supervisor verifies remotely (recorded as remote verification with time and method); low-risk assets self-certify. Delegation (PLT-17) cannot make the person who did the repair the verifier, cannot cover self-certification of safety-critical work, and requires a matching qualification." Priority Must, phase 1a, evidence SME:MD, WF, RT (D2, approved as changed); REG 396.11(a)(3); PR03 3.2, 3.8.

State table (extends A9; Developer completes the full table in the functional spec): In progress -> Completed (technician, guard: closeout level fields complete); Completed -> Closed (verifier or self-certifier, guard: verification rule met); Completed -> In progress (verifier returns it with reason). Audit events: workorders.workorder.completed, workorders.workorder.verified, workorders.closeout.verified_remote, workorders.workorder.closed, workorders.workorder.returned.

Decision (D10, RS roles and audit): 'low-risk asset' = an asset without the safety flag (`asset.SafetyCritical`) and not criticality A, as an admin setting. Decision: a remote verification by the on-call supervisor records time and method (call, message, in person) as required fields; there is no on-call roster in the codebase (grounding_A section 4: not found by on-call, shift), so in Run 3 the on-call supervisor is a permission holder chosen at verify time with the method recorded.

Reuse status: REUSE `IQualificationCheck` (`Identity.Contracts/AccessManagementContracts.cs:66-75`, delegation needs a matching qualification), delegation (PLT-17, `TransferService.cs:289` separation-of-duties precedent), the freeze trigger pattern (`M028_Custody.sql`). NET-NEW: `work_order_closeout`, the signature component (`signature`, WOM-25/51, built in R4) use, and the verification screen scr-wom-verify. Permission area: work_orders (verify as a specific verb, mapped to the existing sign/close actions; close).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Terrence Boudreaux [SME]: a vehicle taken out of service does not return until a different qualified person certifies the repair [V grounding_B1 WOM-28].
- Marcus Delacroix [SME]: 'low-risk asset' is not defined in the text; tie it to the safety flag and criticality [V grounding_B1].
- Walter Fontaine [SME]: the system records the sign-off; screens never say 'compliant' [V grounding_B1 WOM-26].
- Rosalie Thibodeaux [INF]: the screen says what is missing for verification, not just a disabled button.
- The on-call roster is NET-NEW and not built; remote verification records the method only [INF].

## Acceptance

### WOM-28-AC1: Safety-critical needs a different verifier

- **Given** a safety-critical order completed by technician A
- **When** A opens scr-wom-verify and a different qualified supervisor B opens it
- **Then** A has no verify action (403 if attempted), B can verify with a signature at the level the closeout map requires, the order becomes Closed and locked, and audit events workorders.workorder.verified and workorders.workorder.closed are written

### WOM-28-AC2: Low-risk self-certification with reason

- **Given** an order on an asset that is not safety-flagged and not criticality A
- **When** the technician completes and self-certifies
- **Then** a reason is required and recorded, one signature is stored, and the order closes without a second person

### WOM-28-AC3: One-person shift remote verification (SME edge)

- **Given** a safety-critical order and no other verifier on shift
- **When** the on-call supervisor verifies remotely
- **Then** the record shows 'remote verification' with time and method, the completer still cannot verify, and delegation cannot make the completer the verifier or cover self-certification of safety-critical work

### WOM-28-AC4: Permission and isolation (negative)

- **Given** a user with only work_orders.view, a delegate without the matching qualification, and a user of organization B
- **When** each tries to verify
- **Then** the first is refused (403), the delegate is refused with the qualification named, organization B gets 404, and nothing changes status

### WOM-28-AC5: Phone, 320 px

- **Given** a verifier on a 320 px screen with a slow link
- **When** they sign in the signature dialog and the save fails
- **Then** the dialog shows 'Not signed, no connection' with Retry, no Closed state is shown, and exactly one signature exists after the retry

## Out of scope here

The on-call roster and shift model, signature levels (WOM-51), return-to-service asset status (WOM-47), reopen (WOM-31).

## Open questions

- Admin setting values for low-risk (criticality threshold).

## Test notes

backend: guard matrix by closeout level, separation, delegation. api: 403/404. isolation: `work_order_closeout` and `signature` classes with negative controls; freeze trigger test. e2e (@phone): verify at 320 px.
