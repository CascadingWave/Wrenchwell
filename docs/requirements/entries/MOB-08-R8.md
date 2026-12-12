---
id: MOB-08-R8
title: "Provisional label offline and final work order number assigned at sync (offline use)"
module: "Mobile and offline (MOB) - identity of records"
priority: Must
phase: run8
slice: "WS-B"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 23 (MOB-08); Addendum 4.3, G2; closed entry MOB-08 (Run 3); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-08 (closed in Run 3: design and server side). This entry is the app use. The Run 3 entry is not edited."
decisions: ["Addendum D9", "Addendum D10", "R8-19"]
owner-overlap: "MR8-10 (server ids), MR8-19 (create offline), MOB-07"
screens: ["scr-mob-myday", "scr-mob-wo-detail"]
components: ["provisional label generator", "id to number mapping", "ledger mapping row"]
---

# MOB-08-R8 - Provisional label offline and final work order number assigned at sync (offline use)

## Requirement

Full source text (MOB-08, cmms-business-requirements-E-mobile-and-offline.md line 23): "Every record created offline has a **client-generated unique ID** so a retry never creates a duplicate. **1a:** design and server side only (client-generated IDs and idempotent writes are built into the API now); no offline use in the first release. A human-readable, unique work order number cannot be assigned offline: the device shows a **provisional ID** and the **final number is assigned at sync**"

REUSE: the client UUIDv7 IS the final record id (routes honour `Id`), so no id is rewritten anywhere in the queue; the human-readable number comes from the server sequence at apply and is returned in the response. NET-NEW in the app: while offline a created record shows a device-local label "Draft A7F3 (number assigned when sent)"; the short code is not unique, never printable, never put on a label or QR. On apply the app swaps the label for the number and the ledger records the mapping. Requests the same way. Ruling R8-19: the short code is 4 characters from an alphabet without 0, O, 1, I and may repeat across devices.

Screens: scr-mob-myday, scr-mob-wo-detail. Round R2, workstream B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: I need to be able to refer to the job I just made without pretending it has a number yet.
- Walter Fontaine [SME]: a provisional label must never appear on anything that is printed or scanned.

## Acceptance

### MOB-08-R8-AC1: Draft label then number

- **Given** a work order created offline with Id 0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d
- **When** it is shown offline and later synced
- **Then** offline it reads "Draft A7F3 (number assigned when sent)", after apply it reads the server number (for example WO-2026-001482) and the ledger holds both

### MOB-08-R8-AC2: Retry does not duplicate

- **Given** the first send applied on the server but the response was lost
- **When** the app retries the same op
- **Then** the server replays (200, Idempotent-Replayed) and exactly one work order with one number exists

### MOB-08-R8-AC3: Label is not a label (negative)

- **Given** a draft work order
- **When** a print or QR label is requested for it
- **Then** no label is offered and the screen says "Available when sent"

## Out of scope here

Creating the records (MR8-19).

## Test notes

unit (mobile): label generation, mapping. integration: create replay. e2e: web target offline create.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC2 PROVEN-JEST (backend integration, server-only replay): R2SyncServerTests "MOB-08-R8-AC2" + R1aClientIdRouteTests (client-id replay to the same record and number; dev_scratch/suite2-5.log, r2_green*.log); AC3 PROVEN-LIVE (w4b-draft-number.spec.ts W4b-4: "Available when sent", no label/QR/print action on a draft - w4bdev/w4b-draft-number_run2b.log, draft_run1.log, w5bdev/regress-w4b.log).
- NOT-PROVEN AC1: the Draft label -> server number swap is live (W4b-3 request, W4b-4 work order), but "the ledger holds both" is neither built nor tested - no code links the provisional code to the ledger row (audit MOB-08-R8-AC1 hop) and no live assertion reads Sent entries.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Integration: regression/20261114-0357/02-Integration.log (5187/5241 at 242e3a9; none of the 54 failures is in a class named below - all 54 are explained in K8-124..K8-126 and the failed classes rerun 362/362 in regression/20261114-0357/11-rerun-failed-classes.log); structural 1052/1052 at 47b49f3 (regression/20261114-0357/12-structural-47b49f3.log).

- MOB-08-R8-AC1: w6e2-ledger.spec.ts "E2-05 MOB-08-R8-AC1: a work order created offline - the ledger holds both the draft label and the server number" passed [82/96]; the label swap in w4b-draft-number.spec.ts W4b-3 [38/96] and W4b-4 [39/96] - **verified live**.
- MOB-08-R8-AC2: R2SyncServerTests "MOB-08-R8-AC2" and R1aClientIdRouteTests (client-id replay to the same record and number) green in the full integration run - **verified (integration, server-only AC)**.
- MOB-08-R8-AC3: w4b-draft-number.spec.ts "W4b-4 MOB-08-R8-AC1/AC3: a work order created offline reads \"Draft XXXX\" with \"Available when sent\", then its WO number after sync" passed [39/96] - **verified live**.
