---
id: PEN-22
title: "Offline signing (server half: first signing online, server receipt is the time of record)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-22 (CG-16; F3 CG15; REC-56); grounding K3.md PEN-22"
tag: PARTIAL
decisions: ["Addendum D26", "Addendum D8", "Addendum D7"]
owner-overlap: "MOB-18 (offline signatures, phase 1b, Run 8 builds the device component and queue), WOM-25 and WOM-51, PEN-21, AM-22"
screens: []
components: ["SigningCore (first-online guard)", "SignRequest and closeout requests (capturedOffline, clientTime, deviceId)", "app.signature.client_time", "app.record_signature.captured_offline"]
---

# PEN-22 - Offline signing

## Requirement

Full source text: "**Offline signing.** The first signing in a session must be online. Later signings offline use the device component (PIN or phone unlock, MOB-18); the server receipt time is the time of record (DE4)"

Priority: Should (Later). Open question in source: Counsel: F3 Q10.

## Grounding

Tag: PARTIAL (server half exists; the device half depends on Run 8 and cannot be built or tested here).

Evidence (main c0c0c70 only; the Run 8 worktree was not read):
- Server time of record: `signed_at timestamptz DEFAULT now()` and `occurred_at`; `client_time timestamptz` and `device_id text` already exist on `app.signature` (`M038:62-64`, `:70-71`); table tagged "offline-ready" (`SchemaCatalogExtras.cs:91-92`); "The server time is the record" (`docs/architecture/Wrenchwell_Logical_Data_Model_v1.md:26`).
- Late-entry stamps for step signatures: `StepTimingAsync(req.OccurredAt, req.LateReason)` (`SignatureService.cs:109`); closeout signatures set `OccurredAt = now` with no client time (`:195-200`, `:199`).
- Replay safety by `X-Client-Operation-Id` (`ClientOperations.cs:19-30`). No offline queue in `sig-dialog.ts`.
- PIN component exists (`VerifyPinAsync`, `SignatureStepUp.cs:34-50`) with suspension after repeated failures (`SignatureService.cs:311`).

SAF findings for this row:
- SAF-22a: the core phase of MOB-18 is 1b; WOM-25 says "Offline signatures (Run 8)". Run 9 delivers only the server rule.
- SAF-22b: MOB-18 says on a shared device every signature re-authenticates and a phone unlock does not count there; the K text "later offline signings use the device component" holds only on a personal device. The server refuses offline capture on a shared device.
- SAF-22c: closeout signatures carry no `client_time` today; offline closeout signing would need it filled.

## Design

Server half only (D26). No change to the `auth_method` CHECK: the device-attested value is added by Run 8 with its own coordinated migration number (not here).
- Request fields (additive, optional): `capturedOffline boolean`, `clientTime` (timestamptz), `deviceId` on the step, closeout and record signature requests. They are stored in `client_time` and `device_id` on `app.signature` and `app.record_signature`; `app.record_signature.captured_offline boolean NOT NULL DEFAULT false` is added with the table (PEN-25). Closeout and record signatures now store `client_time` and `device_id` when supplied (SAF-22c).
- Guard in `SigningCore`: if `capturedOffline` is true and the session has `first_signed_at` NULL (PEN-21) the request is refused 409 `signature_first_online_required` ("The first signing in a session must be made online."). If the session is a shared-device session, 403 `signature_offline_shared_device`. Otherwise the request is processed by the normal rules; there is no new authentication shortcut on the server until Run 8 adds the device component.
- Time of record: `signed_at` is set by the server at receipt and is the time of record; `client_time` is kept as the claimed capture time and shown beside it, never used for ordering or for the hash. The signed content carries `signedAt` (server). The existing `occurred_at` and late-reason rule for steps is unchanged.
- Idempotency: replay of the same `X-Client-Operation-Id` returns the stored signature, no second row.
- Endpoints: no new route; the existing signing routes accept the fields (`work_orders.sign`, `records.sign`). Audit: `records.signature.refused` and `workorders.signature.refused` carry the reason code; the signed rows carry `capturedOffline`. Retention: unchanged (follows the signature types). RS: signatures and audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: a technician in a mechanical room with no signal needs to finish the job; refusing only the first signing keeps the rule that proves who is holding the phone [INF].
- Walter Fontaine [SME]: the receipt time on the server is the defensible time; the phone clock is a claim, not a fact [INF].

## Acceptance

### PEN-22-AC1: first signing offline is refused
- **Given** a new session of Dana Whitfield with `first_signed_at` NULL and a request `capturedOffline = true`, `clientTime = 2026-11-16T07:55:00-06:00`
- **When** the request is received on 2026-11-16 at 08:30 America/Chicago
- **Then** the answer is 409 `signature_first_online_required`, nothing is stored, and a `records.signature.refused` row carries the code

### PEN-22-AC2: a later offline-captured signing is stored with server receipt time
- **Given** the session has `first_signed_at` 09:30 (an online signing), and a record signature captured offline at 10:05 (`clientTime`) and received at 10:42 with the factors the type requires
- **When** it is submitted
- **Then** the row has `captured_offline = true`, `client_time = 2026-11-16T10:05:00-06:00`, `signed_at = 2026-11-16T10:42:00-06:00` (server receipt, the time of record), and the same applies to a work order closeout signature, which now stores `client_time` and `device_id`

### PEN-22-AC3: shared device is refused
- **Given** a `shared_device` session that has signed online
- **When** a request with `capturedOffline = true` arrives
- **Then** 403 `signature_offline_shared_device`, nothing stored

### PEN-22-AC4: replay does not sign twice
- **Given** the accepted request of AC2 with `X-Client-Operation-Id = 0197a3c2-5e10-7b0e-9c44-2f6a1d3b8e55`
- **When** the same request is sent again
- **Then** the same signature id is returned and exactly one row exists

### PEN-22-AC5: tenant isolation and audit
- **Given** a signature of organization A captured offline and a user of organization B
- **When** B reads or replays it with A's operation id and signature id
- **Then** B gets 404 and sees no row (the A user reads it: negative control), and the refusal of AC1 was written in the same transaction as the refusal

## Deferred

Client half: the device-attested component ("phone unlock", MOB-18), the offline signing queue in the technician client, and the `auth_method` value for the device component. Reason: Run 8 (native mobile) builds them in parallel and the Run 8 worktree is not read here. Builder: Run 8; per D26 they are built in this branch only if Run 8 has merged into main before Round 7, after a rebase.

## Out of scope here

Verifying a device attestation on the server. Making the offline signing queue.

## Open questions

- Counsel: F3 Q10 (offline signature meaning). Not blocking the server rule.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Owner (Gate 5). The orchestrator closes after merge.
- This entry: Server half only (first signing in a session must be online; later offline signings carry the device component; server receipt time is the time of record). The client half is Deferred to Run 8 (D26, RS-16).
