---
id: MOB-07
title: "No entry is lost: offline queue, ledger, written loss definition and visible sync state"
module: "Mobile and offline (MOB) - queue"
priority: Must
phase: run8
slice: "WS-B"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 22 (MOB-07); Addendum 4.1, 4.2, 4.6; Run 8 scope section 1 workstream B; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-07 (Module E); WOM-36 (testable: entry stays until the server confirms). Verified by MR8-03 and MR8-17."
decisions: ["Addendum D9", "Addendum D32", "R8-04", "R8-20"]
owner-overlap: "MR8-03, MR8-17, MR8-11 (store transaction), MR8-16 (sync engine), WOM-36"
screens: ["scr-mob-sync", "scr-mob-sync-ledger"]
components: ["src/queue (codec, ordering, states, ledger, recovery)", "sync indicator component"]
---

# MOB-07 - No entry is lost: offline queue, ledger, written loss definition and visible sync state

## Requirement

Full source text (MOB-07, cmms-business-requirements-E-mobile-and-offline.md line 22): "**Automatic sync** with a visible indicator of what has and has not synced; background retry; **no entry is lost**. "No entry is lost" is **testable only once the loss scenario is defined**: an entry the device showed as accepted that is later missing from the server with no queued copy, no conflict notice and no rejection reason (after sync, retry, app update, restart, low battery, sign-out, or conflict). The acceptance test and any numeric target are **to be set with a practitioner**. **1a behavior:** each save shows saved or failed, and a failed save can be retried from the screen"

NET-NEW queue module over the LocalStore transaction (MR8-11). Written definition (binding): an entry is LOST only if, after the app showed "Saved on this device", (a) no op for it exists on the device as queued, in_flight, conflict, rejected, needs_attention, blocked_* or withdrawn, AND (b) the server has no applied record with its op id or client id, AND (c) the server has no quarantine item, conflict or recorded rejection naming it, AND (d) the user was shown no conflict notice or rejection reason. Invariant I1: every accepted entry is in exactly one of QUEUED, IN_FLIGHT, APPLIED, CONFLICT, REJECTED, QUARANTINED, WITHDRAWN; I2: APPLIED is recorded locally in the same transaction as receipt of the response. Rules: saved only after one local commit; per-record FIFO by `seq` (not wall clock), global send concurrency 1; on start every in_flight returns to queued with the same op id; an op leaves the queue only after `applied` is durably recorded (tombstone kept 30 days for reconcile); 5xx and timeouts retry forever with backoff 5 s to 15 min and jitter, after 10 consecutive failures the op shows "needs attention" but stays queued; 401 refreshes once; 403 or 404 goes to quarantine, never to the bin; 409 or 412 becomes a conflict; 422 becomes rejected with the server reason and the entry stays editable; 426 blocks. Accepted exceptions, stated: an Administrator "wipe now" (MOB-20), a destroyed device, an unrecoverable corrupted store. Rulings R8-04 (targets: 0 lost in 10 000 sequences, 100 ops in under 60 s at 1 Mbps, resume within 30 s of connectivity) and R8-20 (indicator wording; no cap on queue length).

Screens: scr-mob-sync, scr-mob-sync-ledger. Round R2, workstream B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: "Sync later without asking me." She wants one visible line that says whether anything is waiting.
- Walter Fontaine [SME]: a record that vanished is worse than one that is late.

## Acceptance

### MOB-07-AC1: Saved means committed

- **Given** a time entry made offline
- **When** the user taps Save and the process is killed one millisecond after the commit
- **Then** after restart the entry, its op and its ledger row exist and the screen said "Saved on this device, not yet sent"; had the kill come before the commit, none exist and the user never saw "Saved"

### MOB-07-AC2: Visible state in text

- **Given** 0, 3 and 12 ops waiting, one conflict, one 426
- **When** the indicator is shown
- **Then** it reads "All sent", "3 waiting to send", "12 waiting to send", "1 needs attention", "Update required to send your entries" respectively, never by colour alone

### MOB-07-AC3: Rejected stays visible and editable

- **Given** the server answers 422 late_reason_required for a time entry
- **When** the op is processed
- **Then** the op is rejected with the reason shown in the sync center, the entry stays editable, and sending again with a reason applies it

### MOB-07-AC4: Backoff and never drop

- **Given** 5xx answers for 11 consecutive attempts
- **When** the queue retries
- **Then** delays grow from 5 seconds to a 15 minute cap with jitter, after the 10th failure the op shows "needs attention", and it stays queued and is retried

### MOB-07-AC5: Loss predicate (negative)

- **Given** the fault harness MR8-03 seed run
- **When** the loss predicate is evaluated after every step of 500 sequences
- **Then** it never holds for any entry; the mutation case of MR8-03 still makes it hold

## Out of scope here

Network loop (MR8-16), conflict screens (MR8-18).

## Test notes

unit (mobile): queue state machine, ledger. fault suite: MR8-17.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC1 DEVICE-OWED (kill one millisecond after the commit on a phone with SQLCipher; the "Saved on this device, not yet sent" text is shown live in w4a-rejected.spec.ts W4a-3 and w3-photos.spec.ts W3-2, w5bdev/regress-w3w4a.log); AC3 PROVEN-LIVE (w4a-rejected.spec.ts W4a-3: 422 reason on Sync and Rejected, opens pre-filled, Send again, stored exactly once - w4adev/w4a-rejected-1.log, -2.log, w5bdev/regress-w3w4a.log; the 744-hour cap 422 stands in for late_reason_required, K8-96 (5)); AC4 PROVEN-JEST (backoff 5 s to a 15 min cap over 11 failures - wall-clock timing out of reach of a browser run; queue tests in w5cdev/jest_full.log); AC5 PROVEN-JEST (fault-harness AC by definition, mobile/__fault__).
- NOT-PROVEN AC2: live only "All sent" (w4b-myday-strip.spec.ts W4b-2) and the absence of "waiting to send" (w1-refusal-routing); "3 waiting to send", "12 waiting to send", "1 needs attention" and "Update required to send your entries" are not asserted live (all reachable in a browser).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Jest: dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped).

- MOB-07-AC1: "Saved on this device, not yet sent" shown live (w4a-rejected.spec.ts W4a-3 [36/96], w3-photos.spec.ts W3-2 [30/96]); the kill one millisecond after the commit needs a phone with SQLCipher - **resolved, device-owed: process kill around the commit on a device (gate4_evidence.md MOB-07 AC1)**.
- MOB-07-AC2: w6e1-sync-states.spec.ts "E1-09 MOB-07-AC2 / MOB-23-AC2 / WOM-36-AC2 / WOM-36-AC3: the indicator words, ..." passed [73/96] and again in dev_scratch/k8127/syncstates1.log (2/2): "3 waiting to send", "12 waiting to send", "1 needs attention" (a REAL 412), "Update required to send your entries" (the 426 is answered by the harness - the live API cannot refuse the app version), "All synced"/"All sent" - **verified live**.
- MOB-07-AC3: w4a-rejected.spec.ts "W4a-3 MOB-07-AC3 / WOM-36-AC3 / MOB-10-AC3: a 422-rejected time entry shows the server reason, opens pre-filled, is fixed, sent again and stored exactly once" passed [36/96] (the 744-hour cap 422 stands in for late_reason_required, K8-96 (5)) - **verified live**.
- MOB-07-AC4: queue backoff tests (src/queue/__tests__/queue.test.ts) in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped) - a 15-minute wall-clock cap over 11 failures is out of reach of a browser run - **verified (test deliverable)**.
- MOB-07-AC5: the loss predicate over the fault harness (__fault__/scenarios.test.ts) in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped) and the 10 000-seed fault run 13/13 (regression/20261114-0357/07-fault-10000.log) - **verified (test deliverable)**.
