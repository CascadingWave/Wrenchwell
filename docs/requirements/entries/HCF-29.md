---
id: HCF-29
title: "Impairment started or ended away from a signal (server half, 1b)"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-29 (H-C, Pack-2, needs core 1b); grounding G3 (HCF-29); Addendum HR15"
tag: PARTIAL
decisions: ["HR15", "HR6", "HD6", "PD4 pattern", "RR28 pattern (server half only)"]
owner-overlap: "HCF-19 (create), HCF-22 (response), HCF-24 (restoration), HCF-23 (fire watch entry), HCF-25 (instants and elapsed), HCF-21 (not delivered while offline)"
screens: ["healthcare/impairments/new (1a: a signal is needed)", "healthcare/impairments/:id (delivery state)"]
components: ["clientCapturedAt and clientRecordKey on create, response, restoration, fire watch entry", "entry hook (late_entry, late_reason, client_captured_at in entry fields)", "StopSubjectClockAsync optional satisfiedAt", "view field warnings_not_delivered_offline", "RegulatedActorGuard (sync refused)"]
---

# HCF-29 - Offline server half

## Requirement

**Impairment started or ended away from a signal (1b).** An impairment opened or restored on the native app while offline stores device time, occurred-at and recorded-at; the entry is flagged late at sync with a reason (MOB-10); the over-limit flag is recalculated at sync from the stored instants; a warning that should have fired is reported as "not delivered while offline". In 1a (online only) the screen says a signal is needed. Priority: Should (Pack-2, needs core 1b; included in Run 13b scope as the server half only). Source: MOB-10, DE4, PD4; inferred. Open question: none. Native screens and the app queue are not built here.

## Grounding

Tag: PARTIAL. REUSE the queue contract, occurred-at and the `clientCapturedAt` pattern; NET-NEW the server half for impairment entries.

- `Modules.Mobile` is sync reporting and quarantine (`Mobile/MobileSyncService.cs:34-81`). Idempotency by `ClientOperationMiddleware` (`Api/Endpoints/CommentEndpoints.cs:68`) and `actor.ClientOperationKey` (`Retention/RecordSigning.cs:44`); the signature carries `CapturedOffline, ClientTime, DeviceId` (`Retention.Contracts/SigningContracts.cs:137,144`; first online, never a shared device, `RecordSigning.cs:396-398`).
- Fleet precedent: `clientCapturedAt` bounded by server time, `offline_unverified` (`Retention/FleetDriverService.cs:131-141,271-285`; `M221_FleetOfflineFlagColumns.sql:1-25`); Run 14 RR28 repeats it (server half, replay tests).
- `sync` is a refused source on regulated records (`SharedKernel/RegulatedActorGuard.cs:20-23`): a replay is the person's own HTTP request with the idempotency key.
- Record-level late flag exists (M215; `Retention/PackRecordService.cs:303-335`); entry occurred-at is stored with no late check at the entry level (`Retention/PackRecordLinksEntries.cs:340-420`).
- `ISubjectClocks` satisfy stamps the server clock (`Work/DeadlineClocksRun14.cs:291-298`), so an offline restoration within the limit synced after the due would read satisfied LATE (`DeadlineClocksRun9.cs:772`).
- Run 9 recompute is for series calculations; an impairment has none, so "recalculated at sync" = read-time arithmetic from stored instants (HCF-25).

## Design

- Create, response, restoration and fire watch entry accept optional `clientCapturedAt` (device time) and `clientRecordKey`. `clientCapturedAt` later than server time + tolerance (5 minutes) is refused 422 `captured_in_future`; nothing is clamped.
- Occurred-at is the entered instant (write-once, M215). A gap between occurred-at and server receipt beyond `healthcare.late_margin_minutes` sets the late flag and requires `late_reason`; for entries the hook writes `late_entry`, `late_reason` and `client_captured_at` into the immutable entry fields (no new column).
- A replay is a second HTTP call with the same operation id; the stored record is returned (200) and occurred-at never changes. Source `sync` and every non-person source are refused.
- The over-limit flag is read from stored `start_at` and `restored_at` (HCF-25), never from receipt time. `StopSubjectClockAsync` gains an optional `satisfiedAt` so an offline restoration within the limit synced late stays satisfied on time.
- The view derives `warnings_not_delivered_offline`: every lead and the breach instant that fell between `start_at` and the record's recorded-at (the clock did not exist), shown as "not delivered while offline"; no new table. The sweep sends crossed notices once at the first sweep after sync.
- A past start starts the clock breached (existing precedent) and the board marks it over limit at once.
- 1a: the screen says "A signal is needed to record an impairment" (frontend string); no offline queue is built.
- Audit: the entry rows carry `client_captured_at`; `healthcare.impairment.opened` payload `captured_offline` true.

## SME lens notes

AI persona lenses, not experts. Life-safety lens: basements and mechanical rooms lose signal, and the start must count from when the valve was closed, not from when the phone reconnected [SME, HD6]. Platform lens: replay is a person's own request; no trusted sync source on a regulated record [SME, PN]. Not built: native screens (1b).

## Acceptance

### HCF-29-AC1: offline start synced late is flagged and counted from occurred-at
- **Given** Dana Ortiz closes a valve at 2027-06-15 08:00 in a basement with no signal, the device stores `clientCapturedAt` 08:00, and she syncs at 09:40; late margin 60 minutes
- **When** the create arrives at 09:40 with `start_at` 08:00 and `late_reason` "No signal in basement", and once without the reason
- **Then** the call without the reason is refused 422 and nothing is stored; the call with it creates one record with `late_entry` true, the clock starts at 08:00 (not 09:40), the view shows elapsed 100 minutes at 09:40, and the view lists the lead instants before 09:40 as "not delivered while offline"

### HCF-29-AC2: five replays, two devices, one record
- **Given** the same create with operation id OP-12 and `clientRecordKey` "dana-0615-b" sent from two devices
- **When** it is sent five times
- **Then** exactly one record, one clock and one audit `healthcare.impairment.opened` exist, the other calls return the first record with 200, and occurred-at is unchanged

### HCF-29-AC3: offline restoration within the limit, synced after the due, stays within
- **Given** a record started 08:00, the technician restores at 17:50 offline (9 hours 50 minutes) and the call syncs at 19:30 with `clientCapturedAt` 17:50
- **When** the restoration is recorded
- **Then** `over_limit` is false (from stored instants), the clock is satisfied at 17:50 and not read as satisfied late, `late_entry` true with the reason on the entry, and the elapsed shows 590 minutes

### HCF-29-AC4: a capture time in the future and a sync actor are refused (negative)
- **Given** the server time 2027-06-15 09:40 and a sync caller
- **When** a request carries `clientCapturedAt` 2027-06-15 11:00, and a sync-sourced create arrives
- **Then** the first is refused 422 `captured_in_future` (nothing clamped), the sync call is refused 403 `regulated_action_person_only` with `healthcare.impairment.action_refused` audited, and no record exists for either

### HCF-29-AC5: offline replay isolation
- **Given** Dana's offline record key and Nadia Cole of Bravo
- **When** Nadia posts a restoration with Dana's record id
- **Then** she gets 404 with the same body as an unknown id and the record is unchanged; control: Dana's replay returns the record, 200

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
