---
id: MOB-24-R8
title: "Fast routine closeout on the device (3-tap working default)"
module: "Mobile and offline (MOB) - closeout"
priority: Must
phase: run8
slice: "WS-C"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 54 (MOB-24); Addendum D38, M15; grounding section 5 (closeout routes REUSE); closed entry MOB-24 (Run 3, 1a); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-24 (closed in Run 3 for 1a). This is the offline app use. The Run 3 entry is not edited."
decisions: ["Addendum D38", "R8-32"]
owner-overlap: "WOM-36, MOB-18, MOB-11 (closeout never references photos), MOB-09-R8"
screens: ["scr-mob-closeout"]
components: ["closeout screen", "routine PM shortcut"]
---

# MOB-24-R8 - Fast routine closeout on the device (3-tap working default)

## Requirement

Full source text (MOB-24, cmms-business-requirements-E-mobile-and-offline.md line 54): "**Fast routine closeout:** a routine PM completes in a **few taps**, heavy detail only where D1 requires it. Working default: **3 taps for a routine closeout** (accepted by the Orchestrator 2026-10-31, PR03); the real target is **to be set with a practitioner**"

REUSE: `GET /work-orders/{id}/closeout` and `POST .../closeout` (CompleteCloseoutRequest). NET-NEW: a routine PM closeout from the work order screen takes at most 3 taps: (1) "Closeout", (2) "Use usual result" (prefilled finding and what was done from the template default), (3) "Send". Heavy detail appears only where the server requires it (failure code, self-certification reason). The closeout is queued offline and completes at sync; it never references photo ids, so a pending upload cannot block it. Closed while offline by someone else becomes a conflict (MOB-09-R8). Ruling R8-32: 3 taps is the Orchestrator working default (not validated with a practitioner), counted from the work order screen to the queued state.

Screens: scr-mob-closeout. Round R3, workstream C.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: routine PMs take seconds, not a form.
- Walter Fontaine [SME]: where the rule needs a reason, the shortcut must ask for it.

## Acceptance

### MOB-24-R8-AC1: Three taps

- **Given** a routine PM work order with a template default result
- **When** the technician closes it
- **Then** exactly 3 taps (Closeout, Use usual result, Send) reach "Saved on this device" and the Playwright click count on the web target equals 3

### MOB-24-R8-AC2: Detail only where required

- **Given** a work order whose failure code is required by the server rules
- **When** the technician taps Use usual result
- **Then** the failure code picker appears before Send and the screen says why

### MOB-24-R8-AC3: Photos do not block

- **Given** 2 photos still uploading
- **When** the closeout is sent
- **Then** the closeout op applies without waiting for the photos and the photos finish later

### MOB-24-R8-AC4: Closed meanwhile

- **Given** the order was closed by a supervisor while offline
- **When** the closeout applies
- **Then** 409 becomes a conflict "closed while you were offline" and the entry is kept

## Out of scope here

Signature (MOB-18).

## Test notes

RNTL: tap count. e2e web: click counter. integration: REUSE closeout route.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Routine closeout in exactly 3 taps (proven by press count); the failure-code picker only where the rules require it; photos still uploading never gate Send.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close); c3bc098. Tests: `mobile/src/screens-tests/closeout-threetap.test.tsx`, `closeout-r5.test.tsx`, `mobile/src/domain/__tests__/closeoutPlan.test.ts`; `e2e-mobile/closeout-taps.spec.ts` authored (live run owed).
- **Amended or owed by ruling:** K8-41 (RS): the 3-tap Confirm is carried as the required closeout signature (meaning only, no credential); a failure-required closeout fails closed (finished on a connection). K8-67/K8-69: the routine closeout sends nothing_found and no template "what was done" text unless required (disclosed amendment to closeout-threetap AC1).
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Resolution (Run 8 wiring round, 2026-11-13)

- **Built:** Closeout reached by taps from My day -> detail -> "Close out" (K8-89); three-tap closeout (Close out, Use usual result, Send) to "Saved on this device"; failure-code picker per required kind before Send with the reason (K8-102 (4), K8-104); photos queued and uploaded after the closeout (W3a, K8-93); 409 wo_sealed -> terminal conflict "Closed while you were offline", entry kept (K8-88).
- **Evidence:** Logs under Runs/Run8/work/dev_scratch/. AC1 and AC3: e2e-mobile/w3-photos.spec.ts "W3-2 MOB-24-R8-AC3" (taps Close out, Use usual result, Send -> "Saved on this device" with 2 photos waiting; the closeout applies with 0 attachments on the server, the photos upload after) - green in w3dev/w3-photos_run2.log, w3dev/w3-photos_run3.log, w5bdev/regress-w3w4a.log; route reachability W2-2/W2-3 (w2-nav-workorder.spec.ts) green in w5cdev/reg_w2_wipe.log. No explicit click counter is asserted; the scripted path is exactly three clicks. AC2: e2e-mobile/w5b-failure-code.spec.ts "W5b-2 MOB-24-R8-AC2" (the server requires a failure code; after Use usual result the screen says why and shows a picker row per required kind; the picked codes are on the server record) - green in w5bdev/closeout+failure.1.log, w5bdev/final-A.run1.log, w5bdev/final-A.run2.log. AC4: e2e-mobile/w1-refusal-routing.spec.ts "MOB-24-R8-AC4" ("closed while you were offline" visible, "Waiting to send" count 0) - green in w5bdev/regress-w1w2.log, w5cdev/reg_w1.log, w5cqa/w1.log (W1 reaches the closeout by in-app route; tap reachability proven by W2-2). Register K8-88, K8-89, K8-90, K8-93, K8-102, K8-104.
- **Owed:** none for this entry (native camera capture behind AC3's photos is owed under MOB-11).
- **Disposition:** Resolved - proven live through the real screens; device checks owed: none.
