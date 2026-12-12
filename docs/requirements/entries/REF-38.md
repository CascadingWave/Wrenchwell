---
id: REF-38
title: "A clock chain is created once: one exceedance record, one work order, one clock"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-38 (F5-REF-38-1..3); grounding G3 (REF-38)"
tag: PARTIAL
decisions: ["RR11", "RR12", "RR28", "Run 12 S-series person-only guard"]
owner-overlap: "PLT-03 (restore), PLT-06 (idempotency), REF-71 and REF-72 (R7 quick add and offline replay call the same service), REF-09 (R1 posting), REF-24 (R3 restatement), REF-41 (the record and work order it creates)"
screens: ["refrigerant/exceedances/:id (restore gap banner)"]
components: ["pack_record.source_ref (M250)", "ExceedanceService.GetOrCreateAsync", "POST /refrigerant/exceedances", "pre-allocated repair_work_order_id", "IPackWorkOrders", "IReviewClockStarter", "IExceedanceRecordLocator (real implementation, R3 ships a null one)", "IRefrigerantTransactionObserver (R1)"]
---

# REF-38 - A clock is created once

## Requirement

**A clock is created once.** Each exceedance creates its clock chain **exactly once** even if the job runs twice, a restore replays, a device syncs twice (1b) or a user double-submits. Acceptance (F5): replay the same posting 5 times: one exceedance record, one repair work order, one clock; after a backup restore the chain shows the gap and still has one clock (PLT-03).

Priority: Must (Pack-1). Source (F5): PLT-06; PLT-03; PR03 6.7. Open question: none.

## Grounding

Tag: PARTIAL (clock REUSE; record and work order NET-NEW). Source: G3 REF-38.

- Clock: unique index `ux_work_order_clock_subject_start (org, subject_kind, subject_id, clock_template_id, start_event_ref, link_index)` (`M085_ClockEngineHooks.sql:62`), lookup-before-insert (`StartFromEventAsync :553-563`), starter cursor with savepoint (`ClockEventStarter.cs:~108-125`). Review task: `ux_review_task_open_subject` (`M086:107`).
- Work order: a caller-supplied `CreateWorkOrder.Id` makes `ReplayAsync` return the existing order (`WorkOrderCreation.cs:~58-62`, `WorkOrderRulePort.cs:38-42`); `CreateCorrectiveWorkOrderAsync` is unkeyed and person-only (`PackRecordService.cs:428-477`).
- Gap (F5-REF-38-1): nothing makes the exceedance RECORD idempotent: `pack_record` has no source reference (`M089:36-54`, `M114`, `M215`); `pack_record_link` uniqueness is (record, kind, target) only.
- Natural key (F5-REF-38-3): (organization, appliance, root calc run id). Replays arrive from: the posting request resent with the same operation id (`X-Client-Operation-Id`), the Run 8 offline queue, a restore, a recompute that repeats the event.
- RR11: created ONCE in the request of the person who posted, with a write-once `source_ref`; the work order id is pre-allocated.

## Design

- Migration M250: `app.pack_record.source_ref text null`, partial unique index `(org_id, record_type_id, source_ref) WHERE source_ref IS NOT NULL`, added to the immutable trigger so it is write-once. Value `exceedance:<appliance asset id>:<root run id>`. Generic: any pack record type may use it.
- `ExceedanceService.GetOrCreateAsync` (spec 4.1): advisory lock on the key, lookup, allocate the work order id, create the record carrying that id in `repair_work_order_id`, start the clock chain through `IReviewClockStarter` with start key `calc:<root>:limit_exceeded` inline with the same start key the R3 engine uses for its own start (`calc:<root>:limit_exceeded`), so when the R3 job later reads the calc event it finds the clock already started (23505 counts as done) and creates no second one; `IExceedanceRecordLocator` resolves the record by `source_ref` for that job, create the work order from the template with the pre-allocated id, link, notify, audit; one transaction. A unique violation rolls back to a savepoint and returns the winner.
- Replay returns 200 with `replayed: true`, the same record, work order and clock ids, writes nothing. The route uses `RequiresOperationId().ReplayCreatedAsOk()`.
- The record detail shows a restore banner when the operations register holds a restore recorded after the record's creation: "this chain spans a restore on <date>; entries made between the backup and the restore may be missing" (no data is invented).
- Person only (`EnsurePerson`); a non-person is refused and audited.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Platform lens (Priya Nair persona): idempotency has to hold across the server, the queue and a restore, not just a button double click [V F5 PLT-03 note].
- Compliance lead lens: two clocks for one leak means two due dates and an argument at audit; one chain, always [INF].

## Acceptance

### REF-38-AC1: replay the same posting five times (source acceptance)
- **Given** organization Alpha, appliance RK-1A (full charge 100 lb), and Marcus Reyes posting an addition of 22 lb occurred 2027-03-01 22:30 Central (04:30 UTC on 2 March) whose result exceeds, operation id K
- **When** the same request with K is sent five times
- **Then** exactly one exceedance record exists with `source_ref` `exceedance:<RK-1A id>:<root run id>`, one repair work order, one repair clock with start 2027-03-01 and due 2027-03-31, one `refrigerant.exceedance.created` audit row, and calls two to five return 200 with `replayed` true and the same ids

### REF-38-AC2: concurrent creators, one winner
- **Given** the same root run and two requests at once: the posting person's request and a supervisor's confirm of a task for the same key
- **When** both reach the service together
- **Then** one transaction commits the record, work order and clock, the other returns the winner's ids, no orphan work order and no second clock exists, and the unique index is the final guard (a forced 23505 test returns the winner without a 500)

### REF-38-AC3: device syncs twice
- **Given** an offline queue entry for the posting of AC1 (Run 8 contract) delivered, acknowledged late, and delivered again after a reconnect
- **When** the server replays it
- **Then** the transaction table holds one addition, the exceedance chain is still one record, one work order, one clock, and the second delivery returns the stored result

### REF-38-AC4: after a restore the chain shows the gap and still has one clock
- **Given** a test database restored from a snapshot taken after the exceedance was created, with the restore recorded on the operations register, and the device replaying its pre-restore operation
- **When** the replay arrives and Elena Marsh opens the exceedance
- **Then** there is still one record, one work order, one clock, and the detail shows the restore banner with the restore date

### REF-38-AC5: a failing audit writer leaves nothing (atomicity)
- **Given** an audit writer that fails on the exceedance event
- **When** the posting request runs
- **Then** the whole request rolls back: no record, work order, clock, link or notification exists, and the retry creates the chain once

### REF-38-AC6: non-person actors are refused (negative)
- **Given** an import batch row and an API key calling the create route
- **When** each tries to create the exceedance
- **Then** each is refused with 403 `regulated_action_person_only`, `refrigerant.exceedance.action_refused` is written, and no record exists

### REF-38-AC7: isolation with negative control
- **Given** Alpha's exceedance and organization Bravo with an appliance and a root run id that happens to equal the same uuid in a test fixture
- **When** Bravo posts its own exceeding addition and Nadia Cole reads Alpha's record id
- **Then** Bravo gets its own record (the unique index is per organization), Nadia gets 404 for Alpha's id; negative control NC1: Marcus reads Alpha's record, 200; NC2: Marcus replays his own call, 200 replayed

## Deferred

The recompute-found exceedance is a task, not a record (REF-36 case b). Offline native screens are deferred as in Fleet; the server half and replay tests are here and in R7.
