---
id: REC-41
title: "Time of signature from the database clock"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-41; grounding G3 (REC-41); Addendum PD20"
tag: REUSE
decisions: ["PD20", "DE4", "K740", "K761", "R11 of G3"]
owner-overlap: "REC-05 (R1, manifestation shows the time), REC-56 (deferred offline signing), REC-42 (Could, clock health, built in Run 9)"
screens: ["sign dialog (no visible change)"]
components: ["frontend ApiService.post signing-route headers (frontend/src/app/core/api.ts)", "X-Client-Time and X-Client-Clock-Offset-Ms", "RequestContextMiddleware (existing)", "DbClock (existing)", "K761 floor trigger (existing)"]
---

# REC-41 - Time of signature from the database clock

## Requirement

**Time of signature.** The time on a signature is the server time at the moment the ceremony succeeds. Device time is stored as evidence and is never the time of record. Site-local time is for display; stored time is UTC. Acceptance (F3): a phone with a clock one hour fast signs; the signature shows server time and the audit row shows the device offset. Priority: Must (Pack-1). Source: 21 CFR 11.10(e), 11.50(a)(2); DE4; MOB-10; WOM-42.

## Grounding

Tag: REUSE for the time of record, one small PARTIAL for web evidence. Source: G3 REC-41, re-verified on main 6bc2978c.

- Signing time is `clock_timestamp()` through `DbClock` (`Data/DbClock.cs:9-13`, per grounding; `Retention/RecordSigning.cs:416`); a database floor refuses a `signed_at` more than 120 s from the database clock (`M111_SignedAtDatabaseClock.sql:10-20`, per grounding).
- The API reads `X-Client-Time` and `X-Client-Clock-Offset-Ms` on every request into the actor context and sets `Date` on every answer; a malformed value is ignored (`Api/Infrastructure/MobilePipeline.cs:50-96`); the audit row stores them (`Audit/AuditWriter.cs:132,187-189`, per grounding).
- The web frontend never sends them: no match under `frontend/src`; the call helper is `ApiService.post(path, body, headers?)` (`frontend/src/app/core/api.ts:95`). Only the mobile app does (`mobile/src/api/client.ts`).

## Design

- Frontend only: `ApiService.post` adds `X-Client-Time` (ISO) and `X-Client-Clock-Offset-Ms` (`Date.now()` minus the last response `Date` header) for the signing routes: pack-record sign, work-order signing and closeout signing, certification and permit signing. The route list is one constant with a unit test.
- No backend change. Device time is evidence only; the server clock is the time of record; the K761 floor stays.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): a reviewer signs at 06:58 and the site changes clocks that night; stored UTC and display local must show the order correctly [SME]. Platform lens (Priya Nair persona): never trust a device clock, store it only as evidence [SME].

## Acceptance

### REC-41-AC1: a fast device clock does not change the time of record
- **Given** Alpha (synthetic) and a browser whose clock is one hour ahead, Dana Cole signing a closed record
- **When** the web client signs through `ApiService.post` with `X-Client-Time` one hour ahead and the offset 3600000 ms
- **Then** `signed_at` equals the database time within one second (not the device time), the signature shows server time, and the audit row for the signing carries the client time and offset

### REC-41-AC2: the floor still refuses a forged time (negative control)
- **Given** a direct insert into `record_signature` through owner SQL with `signed_at` five minutes off the database clock
- **When** it runs
- **Then** the database refuses it (WW001); a header claiming another time never reaches `signed_at`

### REC-41-AC3: a malformed header is ignored and signing still works
- **Given** a signing request with `X-Client-Time: not-a-time`
- **When** it is sent
- **Then** the signing succeeds with server time, no offset is stored, and the request is noted `client_context_invalid`; the frontend unit test pins that only signing routes carry the headers

### REC-41-AC4: ordering across a clock change, isolation and replay
- **Given** two signatures at 06:58 and 07:05 site time across a fall-back night in America/Chicago, a replayed sign of an already signed slot, and Nadia Cole of organization Bravo signing Alpha's record id
- **When** each runs
- **Then** the two signatures keep UTC order with local display; the replay is refused 409 `slot_signed` with no second signature; Nadia gets 404 and nothing is stored in either organization

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC41_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
