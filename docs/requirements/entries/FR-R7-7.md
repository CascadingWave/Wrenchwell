---
id: FR-R7-7
title: "Queue report exports only through POST with an operation id"
module: "Reporting API and screens"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); CSE-R7-G4-06"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-7 - Queue report exports only through POST with an operation id

## Requirement

The GET export routes of the catalog and saved reports never queue: above queue_rows they answer 422 export_queue_required naming POST /reports/exports, with or without X-Requested-With, nothing stored; POST /reports/exports (an operation id required) queues and is idempotent. The report viewer and saved reports Download CSV queue through that POST after the 422 and show Export queued. The MayQueue check is removed; the service default refuses.

## Acceptance

### FR-R7-7-AC1: GET never queues
- **Given** a report above queue_rows
- **When** it is exported by GET
- **Then** 422 export_queue_required naming the POST route, nothing stored
- Red-first test: FixR4Tests.FR_R7_7_GivenAboveQueueRows_WhenGetExportWithOrWithoutXRequestedWith_Then422QueueRequiredNamingPostAndNothingStored

### FR-R7-7-AC2: POST queues with an operation id
- **Given** the same report
- **When** POST /reports/exports is called
- **Then** without an operation id 400; with one 202, and a repeat answers the same request
- Red-first test: FixR4Tests.FR_R7_7_GivenPostWithoutOperationId_Then400OperationIdRequiredAndNothingStored, FR_R7_7_GivenPostWithOperationId_WhenRepeated_Then202SameRequest

### FR-R7-7-AC3: The screens queue after the 422
- **Given** the report viewer or saved reports
- **When** Download CSV is pressed on a large report
- **Then** the screen POSTs with an operation id and shows Export queued
- Red-first test: viewer.fr7.spec.ts

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. GET exports never queue (422 naming POST), the screens queue through POST with an operation id: a783ab9; tests FixR4Tests FR_R7_7_*, viewer.fr7.spec, CrR2Tests CR2_1, R3QueuedExportTests AC8.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
