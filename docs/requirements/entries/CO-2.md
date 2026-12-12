---
id: CO-2
title: "Carry-over CSE-16 and I-6: remote verification time bound and verification mode set at start"
module: "Work orders (WOM) - closeout and verification"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_C.md section 1b rows CSE-16 and I-6; Runs/Run3/Gate5_Report_Run3.md sections 2.1 and 3 (CSE-16, I-6 ruled); Addendum Run 4 D26"
parent: "CSE-16 and I-6 (Run 3 Gate 4 review). Round R1."
decisions: ["Addendum D26", "Run 3 D14", "Run 3 closeout rulings"]
owner-overlap: "PM-generated multi-asset orders (PMS-09) reach the I-6 path; WOM remote verification (verify_remote); WOM-47 return to service"
screens: ["scr-wom-detail"]
components: []
---

# CO-2 - Remote verification time bound (CSE-16) and mode set at start (I-6)

## Requirement

Two small, local fixes on regulated closeout records. CSE-16: the remote verification time entered by a user has no lower bound, so it can be back-dated. I-6 (ruled): removing an asset line from an order can lower the verification mode; the mode set at start stays for the life of the order. PM generation makes multi-asset orders common, which makes I-6 reachable [V grounding_C section 1b]. Both are Tier 1 behaviour changes listed for Scott. Each fix stays local to its defect, and the server exposes the exact decision to the client (lesson 1: fix rounds introduce regressions) [V grounding_C section 2].

REUSE (confirmed paths): `backend/src/Wrenchwell.Modules.Work/CloseoutService.cs` (remote verification time, near line 466); `backend/src/Wrenchwell.Modules.Work/WorkOrderAssetLines.cs` (asset line removal, lines 117 to 141); audit writer; permission `work_orders.verify_remote` (Supervisor and Administrator only). NET-NEW: the lower bound rule (rule data, not a literal), a stored verification-mode-at-start on the order if it is not already persisted (Developer checks; no new column if it is), the server error codes.

Decision: remote verification time may not be earlier than the later of the order's completion time and (now minus the late-entry margin, 15 minutes, already a Run 3 rule value) and may not be in the future; a verification time outside the bound is refused with the allowed range. The verification mode is fixed at the time the order starts; removing or adding asset lines afterwards never lowers it (it may only stay or be raised by an audited action). New rule values go in a NEW rule-set version, never into an approved one [V grounding_C section 3].

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a verification time that can be moved earlier than the work is a falsified record; the bound is the minimum control [INF].
- Raymond Guidry [SME]: dropping an asset from a safety-critical multi-asset order must not quietly lower the check that applies [INF].
- The exact lower bound (completion time versus last step time) is [U]; lean: completion time with the 15 minute late-entry margin as the tolerance.
- Whether an administrator may raise the mode after start is [U]; lean: yes, audited with reason, never lower.
- Roles/audit: RS. Refusals are logged as refused attempts; nothing is silently clamped.

## Acceptance

### CO-2-AC1: Verification time inside the bound is accepted

- **Given** an order completed at 10:00 site time and a Supervisor with work_orders.verify_remote
- **When** they record a remote verification at 10:20 site time on the same day
- **Then** the verification is stored with the entered time, server time of record and actor, and is audited

### CO-2-AC2: Back-dated verification refused (negative)

- **Given** the same order
- **When** the Supervisor enters a verification time of 09:00 (before completion) or tomorrow 09:00 (future)
- **Then** each is refused with an inline error on the time field naming the allowed range in site time, with the zone label, and nothing is stored

### CO-2-AC3: Mode set at start survives asset line removal

- **Given** a PM-generated order with three assets, one safety-critical, started in the stricter verification mode
- **When** a user removes the safety-critical asset line
- **Then** the order keeps the stricter mode, the removal is audited, and the screen still shows the mode with the word "set at start"

### CO-2-AC4: Mode cannot be lowered by any path (negative)

- **Given** an order started in the stricter mode
- **When** a user adds then removes asset lines, or sends the lower mode directly to the API
- **Then** the lower mode is refused with a stable error code, the order is unchanged, and the refusal is audited

### CO-2-AC5: Permission and scope (negative)

- **Given** a user without work_orders.verify_remote, a user of organization B, and a user at another site
- **When** each tries to record a remote verification
- **Then** the first gets 403, the other two get 404, and no verification row is written

## Out of scope here

Verifier separation rules (unchanged), on-call roster (platform item), signature changes (CO-3).

## Open questions

- Lower bound anchor (completion time versus last step time) and whether an administrator may raise the mode after start.

## Test notes

unit: bound check with fake clock including DST. integration: asset removal with mode kept, 404 and 403 cases. regression: a test per fix naming the previous defect.

## Resolution (Run 4)

- Evidence: Run 4 rounds R1a-R1c on branch feature/20261104-wrenchwell-run4 (commits bfd14f4, 1a9761e and the R1c commit). Remote verification time bounded between the completion and now (2-minute clock-skew tolerance at both ends), refused 422 never clamped, refusal audited; mode set at start never lowered (asset line removal, direct request 409 wo_mode_set_at_start, audited workorders.workorder.mode_change_refused - new name, RS); "set at start" wording on the closeout/verify views. Tests: Integration Run4/CarryOverR1Tests (CO2_*, CO2_Sibling); vitest work-orders-r1c.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
