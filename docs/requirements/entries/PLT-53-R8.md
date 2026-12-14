---
id: PLT-53-R8
title: "Operator and driver on the device: QR badge plus PIN with a limited action set"
module: "Platform (PLT) - mobile touch"
priority: Must
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-H-platform.md line 109 (PLT-53); Business_Requirements PLT-53, MOB-22; grounding section 3 (BadgeService, badge.idle_minutes); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "PLT-53 (closed for 1a, web). This entry is the 1b mobile touch. The earlier entry is not edited."
decisions: ["Addendum D14", "R8-43"]
owner-overlap: "MOB-22, MOB-18, MR8-05"
screens: ["scr-mob-workstation", "scr-mob-myday"]
components: ["badge sign-in screen", "limited action set", "PIN rotation prompt"]
---

# PLT-53-R8 - Operator and driver on the device: QR badge plus PIN with a limited action set

## Requirement

Full source text (PLT-53, cmms-business-requirements-H-platform.md line 109): "**Operator and driver role**: a limited role for people who do pre-use inspections, daily vehicle reports and requests but are not maintenance staff; no per-seat limits (P2). **Sign-in by QR scan plus PIN** on a shared or personal device, **fully specified here with no 1a dependency on MOB-22 or the native app** (the web app is enough). A printed QR can be copied, so the QR alone gives nothing: the **PIN is required**, the QR can be revoked and reissued, and the role can do **only a defined set of actions** (its own inspections and reports, requests), never approve, sign for others, export or administer. **PIN rules (admin-set values, none fixed by the product):** lockout after an admin-set number of failed attempts, with a reset by a supervisor; PIN rotation at an admin-set interval and on reissue of the QR; idle sign-out on shared devices (PLT-19). **Daily vehicle reports and inspections made by this role carry occurred-at and recorded-at with the late-entry flag and reason** (MOB-10), so a report written later is not shown as written at save time"

REUSE: `BadgeService`, PIN required (QR alone gives nothing), QR revocable and reissuable, lockout after N failed attempts with supervisor reset, PIN rotation interval, idle sign-out. NET-NEW on the device: a badge scan sign-in for the Operator and Driver role on a shared or personal device, showing ONLY own inspections and reports, requests, and never approve, sign for others, export or administer. Reports made offline carry occurred-at and recorded-at with the late flag and reason (MOB-10). Ruling R8-43: lockout N, rotation interval and idle time are the existing admin-set values; the device adds no number of its own.

Screens: scr-mob-workstation, scr-mob-myday. Round R4, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Terrence Boudreaux [SME]: the driver scans a badge, types a PIN, does the pre-trip, done.
- Priya Nair [SME]: a QR alone must give nothing.

## Acceptance

### PLT-53-R8-AC1: Badge plus PIN

- **Given** a valid badge and the right PIN
- **When** the operator signs in
- **Then** my day shows only their inspections and requests

### PLT-53-R8-AC2: QR alone gives nothing (negative)

- **Given** a valid badge scanned with no PIN
- **When** the user taps Continue
- **Then** access is refused and the generic message shows

### PLT-53-R8-AC3: Limited actions

- **Given** an operator session
- **When** the user looks for approve, export and administer
- **Then** none is offered and direct calls return 403

### PLT-53-R8-AC4: Late report

- **Given** a daily vehicle report written 5 hours later in a dead zone
- **When** it syncs
- **Then** it carries the late flag and the reason entered

## Out of scope here

Pack inspections (DVIR) offline (MR8-30).

## Test notes

unit (mobile): action set. integration: badge route (REUSE). e2e web: badge flow.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** Mobile badge sign-in (POST /mobile/auth/badge) with the Operator/Driver limited action set, web lockout values, IP allow-list; operator my day over GET /mobile/preuse; workstation identity fail-closed (K8-65).
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** AC1/AC4 are built over the EXISTING pre-use inspection routes - no daily-vehicle-report entity exists or was invented (K8-48); no PIN rotation interval exists (K8-48, for Owner). Native camera badge scan on a device is an owed device check.
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Stays Open.
- PLT-53-R8-AC1 (badge + PIN -> My day shows only their inspections and requests): badge + PIN to the operator's My day with their pre-use check is PROVEN-LIVE as the precondition of e2e-mobile/w5b-late-report.spec.ts "W5b-5a" (green w5bdev/final-B.run1.log, final-B.run2.log) and w5b-switch-user.spec.ts "W5c-1" (w5cdev/switch_green1-3.log); NOT-PROVEN: "only theirs" (no other operator's item asserted absent) and requests (the operator My day lists pre-use checks only, K8-58).
- PLT-53-R8-AC2 (badge with no PIN -> Continue refused, generic message): NOT-PROVEN - no live spec; browser-reachable on scr-mob-workstation.
- PLT-53-R8-AC3 (approve, export, administer not offered; direct calls 403): PROVEN-JEST (backend integration, server-only half) R4aMobileBadgeTests; "not offered" holds by construction - the phone shell offers only My day / Scan / New / Sync / Settings (W2-5, w2-nav-shell.spec.ts, green w5cdev/reg_w2_wipe.log).
- PLT-53-R8-AC4 (late report carries the late flag and the reason): PROVEN-LIVE - "W5b-5a PLT-53-R8-AC4" (server record lateEntry true and lateReason equal to the entered reason) green w5bdev/final-B.run1.log, final-B.run2.log (K8-102 (2): no mobile pre-use mockup exists - for Owner's eye).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Owner's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Integration: regression/20261114-0357/02-Integration.log (5187/5241 at 242e3a9; none of the 54 failures is in a class named below - all 54 are explained in K8-124..K8-126 and the failed classes rerun 362/362 in regression/20261114-0357/11-rerun-failed-classes.log); structural 1052/1052 at 47b49f3 (regression/20261114-0357/12-structural-47b49f3.log).

- PLT-53-R8-AC1: w6e1-badge.spec.ts "E1-16/17 PLT-53-R8-AC2 + AC1: badge without PIN refused generically; badge + PIN shows only her checks" passed [59/96] (asserts her pre-use checks, none of the technician's work orders, and her Requests on My day) - **verified live**.
- PLT-53-R8-AC2: the same E1-16/17 [59/96] (a valid badge with no PIN: Continue refused with the generic message, no badge sign-in request sent) - **verified live**.
- PLT-53-R8-AC3: R4aMobileBadgeTests (direct calls 403) green in the full integration run; "not offered" by construction - the operator shell is the five tabs, w2-nav-shell.spec.ts "W2-5 shell: My day shows the five-item tab bar and each tab opens its screen" [21/96] - **verified (integration, server-only AC)** for the 403 half, **verified live** for the shell.
- PLT-53-R8-AC4: w5b-late-report.spec.ts "W5b-5a PLT-53-R8-AC4: a pre-use report written 5 hours later, offline, reaches the server with the late flag and the reason" passed [52/96] - **verified live**.
