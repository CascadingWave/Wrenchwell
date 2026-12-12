---
id: REF-72
title: "Offline entry and occurred-at ordering (server half)"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-72; grounding G5 (REF-72); Run 14 Addendum RR28, RR7, RR11"
tag: PARTIAL
decisions: ["RR28", "RR7", "RR11", "RR12", "CG14", "D9 (Run 8)", "FL24"]
owner-overlap: "REF-09/10 (transaction), REF-23/24 (series calculation and restatement, R3), REF-38 (once-only exceedance, R4), REF-30..35 (clock start from occurred-at, R3), MOB-10 (late margin), Run 8 queue contract"
screens: ["None new on the server half; web late entry exists on the posting screen; native screens deferred"]
components: ["R2 posting route (reused)", "Run 8 queue contract", "ClientOperations idempotency middleware", "CalcRecomputeWorker", "layout occurrence block"]
---

# REF-72 - Offline entry and occurred-at ordering (server half)

## Requirement

In the native app an addition made offline stores occurred-at and device time, syncs, and the server recalculates in occurred-at order. A clock created at sync starts on the occurred-at date, flagged late if beyond the admin margin (MOB-10). Two technicians' additions to the same appliance both post (transactions are append-only, so there is no field conflict), and the rate is recomputed once. Replays create no duplicates (REF-38). Acceptance (F5): two offline additions to one appliance sync in reverse order; the final rate equals the rate if they had synced in order.

Priority (F5 file): Should (Pack-2). Source: MOB-10; DE3; DE4; PLT-03; SME:CL, PN. Open question: none.

## Grounding

Tag: PARTIAL (RR28). Queue contract and series recompute are reused; this round proves them for refrigerant and adds the late-entry flag at sync. CG14 is largely BUILT.

- Run 8 queue contract: replays the existing REST routes one by one, per-record FIFO, client UUIDv7 as the record id, `X-Client-Operation-Id` as the idempotency key, `occurredAt` and `clientTime` per op (`docs/architecture/Wrenchwell_Run8_Architecture_Addendum_v1.md:118-129`, D9 :186); server headers `X-Device-Id`, `X-Client-Time`, `X-Client-Clock-Offset-Ms` (`Api/Infrastructure/MobilePipeline.cs:51-97`); idempotency middleware `ClientOperations.cs:11-45`; create replay answers 200 with the first body (`ReplayCreatedAsOk`, `Pipeline.cs:562-582`); quarantine replay keeps occurredAt (`QuarantineReplayDispatcher.cs:24`).
- Pack records: `occurred_at`, `late_entry`, `late_reason` immutable (M215 `tg_immutable_occurrence`); offline verdict columns immutable by M222; per-layout margin in the `occurrence` block.
- Ordering built: `CalcRunService` takes `OccurredAt`, derives the as-of date site-locally (`CalculationServices.cs:320-335`); a series run earlier than the latest current run queues a recompute (doc :295-298), executed by `CalcRecomputeWorker` (:826-845) with savepoints and idempotent supersession (`:405-408 SupersedeAsync`). The leak-rate calculation is a SERIES calculation keyed per appliance (RR7), so no second ordering mechanism is built.
- F5-REF-72-2 (blocker class): keep the replay a normal route call under the user's token; never name a `sync` actor source on these routes (the guard refuses it, F1066 `Run13RoundR5Tests.cs:322-330`). Quarantine accept replays as the ORIGINAL user (D13), compatible.
- F5-REF-72-3: the clock created at sync takes its start from the transaction's occurred date (R3 clock start from entry events); creation is idempotent on (transaction id, clock template) (R4 `source_ref` unique).
- F5-REF-72-4: verify the recompute chain orders by `OccurredAt, CreatedAt, Id`; add the reverse-order acceptance test red-first.
- F5-REF-72-5: native screens and real-device behaviour are out of scope (S28, FL24 pattern): server half only; the client half is an owed check.

## Design

- No new endpoint, table or job. The R2 posting route accepts `occurredAt` and `clientTime` with the standard mobile headers; late entry (occurred more than the admin margin before the server receipt, pack setting `refrigerant.late_margin_minutes`) sets `late_entry` true with the person's reason, and writes `refrigerant.transaction.late_entry` (R2's event, asserted here). The server never trusts a client value for the verdict; the margin is compared with the DB clock.
- Reverse-order sync: both rows post (append-only); each series run queues at most one recompute request (idempotent); the worker recomputes the series in (occurred, created, id) order and supersedes older results; the old results stay visible as superseded. A restated result may newly exceed: per RR11 an exceedance created by the first request (the posting person's) stays unique; one found only by the recompute is a task and a data-quality item, never auto-created.
- Clocks: a clock created from a replayed exceedance starts on the occurred date, flagged `late` if beyond the margin; replaying five times gives one record, one clock chain, one work order.
- Quarantine: a replay refused for a stale hold or a validation error follows the existing quarantine path and, when accepted, replays as the original user with occurredAt preserved.
- Mobile: if the mobile app is touched, only fixtures and the queue contract test list the new route; no native screen. Owed: real-device offline behaviour, staleness limit, the margin value with a practitioner.
- Audit: events as built plus `refrigerant.transaction.late_entry`. RS: isolation, person token, DB clock for the receipt time.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician [SME:CL, INF]: the basement has no signal; the entry must keep the time I did it, not the time it uploaded.
- Planner [SME:PN, INF]: two people topped up the same unit the same afternoon; neither should overwrite the other, and the rate should settle once.

## Acceptance

### REF-72-AC1: two offline additions synced in reverse order equal the in-order rate (source acceptance)
- **Given** appliance RTU-4 (full charge 120.000 lb, illustrative parameter set, rolling method), Maria Ortega's addition A of 6.000 lb occurred 2027-03-02 10:00 site-local and Tomas Reyes's addition B of 9.000 lb occurred 2027-03-02 15:30, both made offline
- **When** B syncs first and A syncs second (client UUIDs, operation ids, `occurredAt` each)
- **Then** both transactions exist, the series is recomputed once in occurred order, the final result for the series equals the result computed when A syncs before B (compared on `rate_percent_exact`), and the superseded B-first result stays visible

### REF-72-AC2: replay creates no duplicates
- **Given** a queued addition that exceeds the threshold
- **When** the device replays the same operation five times (same `X-Client-Operation-Id` and client UUID), including once after the response was lost
- **Then** one transaction, one result, one exceedance record, one clock chain and one work order exist, and each replay returns 200 with the first body

### REF-72-AC3: clock starts on the occurred date, flagged late beyond the margin
- **Given** margin 240 minutes (illustrative setting), an exceeding addition occurred 2027-03-02 and synced 2027-03-05
- **When** the exceedance clock is provisioned
- **Then** its start is the site-local date 2027-03-02, the transaction is `late_entry` with the person's reason, `refrigerant.transaction.late_entry` is written, and the clock is flagged late

### REF-72-AC4: no sync actor, person token only (negative)
- **Given** the replay of a regulated refrigerant write
- **When** the same call is made once with the technician's token and once with a request naming source `sync`
- **Then** the first succeeds as the person (source ui or api), the second is 403 `regulated_action_person_only` and audited; a replay by a user without `refrigerant.create` is 403 and lands in quarantine, not as a stored row

### REF-72-AC5: concurrency, same appliance
- **Given** Maria and Tomas posting to RTU-4 at the same moment while a recompute runs
- **When** both requests commit
- **Then** both rows post with distinct ids, the recompute request count for the series is one (idempotent enqueue), and no result is edited in place

### REF-72-AC6: isolation with negative control
- **Given** a replay for RTU-4 (Alpha Plant 1) sent by a Bravo user with a copied client UUID, and one by an Alpha technician at Plant 2 only
- **When** each replays
- **Then** both get 404 with the unknown-id body and nothing is stored; NC1 (Plant 1 technician replay, 200) and NC2 (a first-time Plant 1 post, 201)

## Deferred

Native app screens for offline entry (as Fleet FLT-60); real-device offline behaviour and the staleness limit (owed with a practitioner); a "your queued additions" list in the app.
