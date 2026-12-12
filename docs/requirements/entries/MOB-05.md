---
id: MOB-05
title: "Core offline items: cycle count, safety-step acknowledgement and permit viewing (pack items excluded)"
module: "Mobile and offline (MOB) - technician flows"
priority: Must
phase: run8
slice: "WS-C"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 20 (MOB-05); Addendum D25, section 10; digest requirements MOB-05; grounding section 5 (safety-ack route REUSE); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-05 core items (Must). Pack items (DVIR, refrigerant) are Should and OUT of Run 8 (MR8-30). 1a online with occurred-at."
decisions: ["Addendum D25", "Addendum D26", "R8-31"]
owner-overlap: "MOB-10, MOB-04, MR8-30 (pack rows deferred)"
screens: ["scr-mob-wo-detail", "scr-mob-checklist", "scr-mob-countsheet", "scr-mob-step"]
components: ["safety acknowledgement", "cycle count entry", "permit view and start gate"]
---

# MOB-05 - Core offline items: cycle count, safety-step acknowledgement and permit viewing (pack items excluded)

## Requirement

Full source text (MOB-05, cmms-business-requirements-E-mobile-and-offline.md line 20): "The same offline set covers: driver vehicle inspection report (pack), refrigerant transaction (pack), cycle count, safety-step acknowledgment, permit viewing. **1a behavior:** the same entries are made online, with occurred-at and recorded-at (MOB-10), so a report written after the fact is not shown as made at save time"

REUSE: `POST /work-orders/{id}/safety-ack` (SafetyAckRequest with OccurredAt, LateReason), `/permits`, and the Run 5 inventory count routes ([U] route names confirmed by the Developer at R3 start). NET-NEW app behaviour per D25: a permit is viewable from cache with "as of <time>"; STARTING permit-required work offline is allowed only if the cached permit is valid beyond now, otherwise a hard stop "Permit expired or missing: connect to check"; CLOSING finished work is never blocked; the server re-validates at apply and FLAGS `permit_expired_offline` (a flag, never a discard). Safety-step acknowledgement stores occurred-at and queues. Cycle count: counted quantities for assigned count lines are queued; variance is computed on the server. Ruling R8-31: what is enforced offline is stated per permit type on the permit screen ("Enforced offline: start; flagged at sync: expiry").

Screens: scr-mob-wo-detail, scr-mob-checklist, scr-mob-countsheet, scr-mob-step. Round R3, workstream C.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: expired while offline is FLAGGED at sync, not hidden; blocking the start is acceptable, blocking the close is not.
- Rosalie Thibodeaux [SME]: I accept a hard stop on starting hot work with a stale permit.
- Gwendolyn Hebert [SME]: the count I do in the cage has no signal.

## Acceptance

### MOB-05-AC1: Start blocked on an expired cached permit

- **Given** a permit cached at 07:12 that expired at 09:00 and the time now 10:30, offline
- **When** the technician taps Start on the permit-required job
- **Then** a hard stop "Permit expired or missing: connect to check" shows with the as-of time and the job is not started

### MOB-05-AC2: Close never blocked

- **Given** finished work whose permit expired at 11:00 while the technician was offline and closed at 11:20
- **When** the closeout syncs
- **Then** the closeout applies and the server records the flag permit_expired_offline for the auditor

### MOB-05-AC3: Safety step acknowledged offline

- **Given** a safety step acknowledged at 07:40 offline
- **When** it syncs at 13:00
- **Then** the acknowledgement keeps occurred-at 07:40 and is applied once

### MOB-05-AC4: Cycle count offline

- **Given** 12 count lines assigned and downloaded
- **When** the counts are entered offline and synced
- **Then** 12 counted quantities arrive once and the variance appears on the server, not on the device

## Out of scope here

DVIR, refrigerant, REF/HCF/FLT/SAF/FDA pack offline rows (MR8-30).

## Test notes

unit (mobile): permit gate. integration: permit flag at apply (server). e2e web: gate.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Permit start-gate from the cached permit with its "as of" time (start blocked when not valid beyond now, close never blocked; the server flags permit_expired_offline), safety acknowledgement, cycle count sheet with counted quantities only.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/domain/__tests__/permits.test.ts`, `mobile/src/screens-tests/permit-countsheet.test.tsx`, `checklist-safety-r5.test.tsx`.
- **Amended or owed by ruling:** K8-42 (RS): count sheets are gated on inventory.count (a baseline Technician holds inventory.view only); K8-40 (C6): one PUT per count line; K8-70: the safety acknowledgement is order-level from the safety panel (no step type is a safety type).
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC2 PROVEN-JEST (backend integration, server outcome): W5aServerTests MOB-05-AC2 - the offline closeout after permit expiry applies and audits workorders.permit.expired_offline once (register K8-101 (2), K8-103 "W5aServerTests 5/5 green"; no per-test log kept). No live walk with an expired permit.
- NOT-PROVEN AC1: no live spec taps Start on a permit-required order with an expired cached permit (Jest only; a browser can reach it).
- NOT-PROVEN AC3: no live spec acknowledges a safety step offline and checks occurred-at on the server (server contract R3ContractTests / R5aFeedTests only).
- NOT-PROVEN AC4: no live spec enters cycle counts offline (no count sheet spec at all).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Integration: regression/20261114-0357/02-Integration.log (5187/5241 at 242e3a9; none of the 54 failures is in a class named below - all 54 are explained in K8-124..K8-126 and the failed classes rerun 362/362 in regression/20261114-0357/11-rerun-failed-classes.log); structural 1052/1052 at 47b49f3 (regression/20261114-0357/12-structural-47b49f3.log).

- MOB-05-AC1: w6e1-checklist.spec.ts "E1-13 MOB-05-AC1: offline Start on a permit-required order whose cached permit expired -> the hard stop with the as-of time; not started" passed [62/96] - **verified live**.
- MOB-05-AC2: W5aServerTests MOB-05-AC2 (the offline closeout after permit expiry applies and audits permit_expired_offline once) green in the full integration run - **verified (integration, server-only AC)**.
- MOB-05-AC3: w6e1-checklist.spec.ts "E1-12 MOB-05-AC3: a safety acknowledgement made offline keeps its occurred-at when it syncs later, applied once" passed [61/96] - **verified live**.
- MOB-05-AC4: w6e1-count.spec.ts "E1-25 MOB-05-AC4: 12 count lines entered offline arrive once; the variance is on the server, not the device" passed [63/96] (log evidence: CNT-000006, 12 lines, server review submitted) - **verified live**.
