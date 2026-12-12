---
id: FLT-60
title: "Offline use (core 1b), server half and web late entry"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R5"
status: Resolved
source: "F4 file row FLT-60; FG12; grounding G4 (FLT-60)"
tag: PARTIAL
decisions: ["FL9", "FL10", "FL24", "FLD7", "Run 12 Addendum S28", "PEN-53"]
owner-overlap: "MOB-05, MOB-10, MOB-09 (mobile queue), PD4 (hold cache pattern), PEN-53 (hold status contract), PEN-22 (offline signature), FLT-23, FLT-25, FLT-26, FLT-30, FLT-31"
screens: []
components: []
---

# FLT-60 - Offline use (core 1b), server half and web late entry

## Requirement

**Offline use (core 1b).** DVIRs and driver acknowledgments queue on the device with device time and sync later (MOB-05, MOB-10, MOB-08 client IDs). The vehicle hold is cached; offline the hold check uses the cached status with the administrator's staleness limit, and a stale cache blocks a "no defects" submit; anything unverified is flagged at sync (PD4 pattern). **CORE GAP FG12** (PD4 covers permits only).

Priority (F4 file): Should (Pack-2, with core 1b)

Source (F4 file): CORE MOB-05, MOB-10, MOB-09, PD4; SME:RT, TB

Open question (F4 file): Staleness limit: practitioner

## Grounding

Tag: PARTIAL. REUSE: queue replay of existing write routes with idempotency keys, PEN-53 hold status read contract, PEN-22 offline signature grant, device registry and quarantine. NET-NEW (server only): a generic `offline_unverified` stamp on a pack record created from a replayed device envelope when the hold check used was stale, a flag and supervisor notice at sync, and the occurred-at ordering contract on the web late-entry path. Ruling FL24: no new native screen; client half and real-device behaviour are owed human checks.

- Queue replays existing write routes one at a time (D9): `Api/Endpoints/MobileSyncEndpoints.cs:9-12`; client queue `mobile/src/queue/index.ts` (`QueueWarningAt = 1000`, `QueueHardStopAt = 5000`, lines 15-16). Pack record create, sign and entry routes carry `.RequiresOperationId()` (`Api/Endpoints/PackRecordEndpoints.cs:25,60,64`), so a replayed DVIR is idempotent server side.
- Device feed collections are a closed list: `Mobile/MobileSyncService.cs:262` (`work_order, asset, checklist, document, part, location, lookup, permit, count`). No `pack_record` collection; the native app has no pack-record screen (`pack_record` appears in `mobile/src` only in generated `api/schema.d.ts`).
- Offline signing: PEN-22 (`M204_OfflineSignatureMethod`, `Identity/OfflineGrantSigner.cs`).
- Hold cache server contract (FG12 server half, PEN-53): `GET /hold-status`, per asset and per location, `PUT /hold-status/settings` (`Api/Endpoints/R7Endpoints.cs:78-87`); `HoldStatusReader` returns `as_of` (database clock) and `staleness_limit_minutes` (rule `mobile.offline` / `offline.status_staleness_minutes`, 5 to 1440; `Assets/HoldStatus.cs:123-125,170-175`).
- PD4 as built for permits on the device: `mobile/src/domain/permits.ts` (`permitStartGate`); server flags `permit_expired_offline` at sync. "Flagged at sync" exists for closeouts only (Run 12 addendum premise 5), not for pack-record submissions.
- Late entry: a pack record has no occurred-at column (M089:36-55; pre-use got `occurred_at` and `late_entry` in M209); the DVIR late flag is the R2 layout field plus service rule (FLT-26).

Spec-accuracy findings:
- F4-FLT-60 "PD4 covers permits only": still true on the device; PEN-53 added the hold analogue on the server.
- F4-FLT-60 cites MOB-08 client ids: built as `X-Client-Operation-Id` (`RequiresOperationId`).
- F4-FLT-60 needs the native app to render a DVIR form; Run 12 ruling S28 limited native work to the permit gate and procedure view. Ruling FL24 keeps this row to the server half and the web late-entry path.

## Design

- Server flag (additive): nullable columns on `app.pack_record`: `offline_unverified boolean not null default false` and `client_hold_as_of timestamptz null` (new migration, number assigned at build; RLS and org_id unchanged since it is the existing table). The R2 fleet DVIR submit route accepts optional request fields `clientCapturedAt` (device time, stored as occurred-at source) and `holdCheckAsOf` (the `as_of` of the cached hold status the device used). Rule: if `holdCheckAsOf` is present and `capturedAt - holdCheckAsOf` exceeds the staleness limit in force at capture, OR the vehicle has a hold created between `holdCheckAsOf` and the server's receipt, the record is stored (a regulated report is never dropped) with `offline_unverified = true`, a `fleet_offline_unverified` notice goes to the shop lead (FLT-59), and a "no defects" check is stored but flagged `offline_unverified` and does not lift or hide the hold.
- Occurred-at ordering: the web late-entry path (FL9) and the replay path order records for a vehicle by occurred-at, then recorded-at (server time, never editable). The hold check at replay uses the vehicle state AT the occurred-at instant for the flag, and the live state for refusal (a no-defect report on a vehicle held now is refused with the exact message "This vehicle is held: defect awaiting certification." even from a replay; the envelope goes to the device registry quarantine as held for decision by `devices.administer`, existing).
- Staleness limit: data, existing rule `offline.status_staleness_minutes` (5 to 1440); the pack ships no value; a practitioner sets it (owed check).
- Endpoints: no new routes; existing `GET /hold-status` (as built), existing DVIR submit (checklists.execute, R2). Permission area.verb unchanged.
- Audit (new, three segments): `records.packrecord.offline_flagged` (record id, `holdCheckAsOf`, `capturedAt`, limit, reason). Existing quarantine events reused. Retention: stamped record follows its type. RS: audit, external accounts (none), isolation (hold status is read per asset with the standard site check).
- Native client (cache, screens): not built (FL24).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: the yard has no signal; the report must still be accepted and the doubt shown, never a lost report.
- Terrence Boudreaux [SME]: a stale hold cache must never let a "no defects" pass as clean; flag it for the shop lead.

## Acceptance

### FLT-60-AC1: stale cache flags the report, not drops it (source acceptance, server half)
- **Given** the staleness limit 60 minutes, TRK-14 cached as not held at 2027-03-02 07:00 America/Chicago, and driver Aaron Pitre's device queues a DVIR captured at 2027-03-02 14:10 with `holdCheckAsOf` 07:00
- **When** the device syncs at 18:40 and the server replays it
- **Then** the record is stored with `offline_unverified = true` and occurred-at 14:10, recorded-at 18:40 (server), the shop lead gets `fleet_offline_unverified`, and `records.packrecord.offline_flagged` is written with both times and the limit 60

### FLT-60-AC2: no-defect submit against a hold refused even from a queue (negative)
- **Given** TRK-14 held since 2027-03-02 18:12 (uncertified defect) and a queued "no defects" DVIR captured at 2027-03-02 19:00 with a fresh cache `as_of` 18:00
- **When** it replays at 21:00
- **Then** the server answers 409 with "This vehicle is held: defect awaiting certification.", the envelope is held in quarantine for `devices.administer` to decide, no DVIR row is created, and the hold stays

### FLT-60-AC3: replay is idempotent
- **Given** the AC1 envelope delivered twice with the same `X-Client-Operation-Id`
- **When** both arrive (including concurrently)
- **Then** exactly one DVIR and one `records.packrecord.offline_flagged` row exist and the second response is the first result

### FLT-60-AC4: web late entry and ordering
- **Given** a web late entry on 2027-03-03 at 09:15 for occurred-at 2027-03-02 17:45, and a device replay with occurred-at 2027-03-02 18:05 for the same vehicle
- **When** the vehicle's DVIR list is read
- **Then** rows order 17:45, 18:05 by occurred-at, each shows its recorded-at, the late flag follows the per-layout margin (FL9), and the web entry needs no `holdCheckAsOf`

### FLT-60-AC5: isolation with negative control
- **Given** Alpha's TRK-14 and Bravo's user holding a replay envelope that names Alpha's vehicle id
- **When** Bravo's device syncs it, and an Alpha out-of-site driver syncs the same
- **Then** both get `404` with the unknown-vehicle body, nothing is stored or quarantined in Alpha; control NC1 (Alpha in-site driver, 200) and NC2 (a Bravo envelope for Bravo's vehicle stores in Bravo only)

### FLT-60-AC6: unverified flag cannot be set or cleared by a client claim
- **Given** a request that sends `offline_unverified: false` and a forged `holdCheckAsOf` of 2027-03-02 14:00 for a capture at 14:10 when the server clock shows the vehicle was held at 13:50
- **When** it is received
- **Then** the server ignores the client flag, computes the flag itself from its own hold history (flag true), and audits it; the staleness limit read is the server's value

## Deferred

The native DVIR screen, the device hold cache with the stale-block on "no defects", the `pack_record` sync collection and real-device offline behaviour are not built in this run (rulings FL24 and S28). Reason: native work in a pack run is capped; client half is a mobile run. Who builds it: the next mobile run with the human device checks owed (real device, airplane mode, staleness limit set by a practitioner).
