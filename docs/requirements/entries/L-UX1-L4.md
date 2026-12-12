---
id: L-UX1-L4
title: "Recents are written back (and audited) on read; parallel reads can answer 412"
module: "Platform (PLT)"
priority: Should
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Gate5_Report_UX1 lead L4; Runs/Run2/work/leads.md section 2.2; Architecture Addendum v1 D13"
parent: "UX1 recents (GET /me/recents)"
decisions: ["D13"]
owner-overlap: "UX1 usability standard"
screens: []
components: []
---

# L-UX1-L4 - Recents written on read

## Requirement

`GET /me/recents` drops records the person can no longer open and writes the shortened list back, with an audit event `preference.changed`; under parallel reads the write can answer 412 [V leads.md 2.2]. Decision D13, minimal: keep the contract pinned by the existing test (the dropped id is removed from storage after a read), but make the prune best-effort: a concurrency or update failure is caught and ignored (the next read retries) and the filtered list is still returned. The audit event on a read that dropped something remains and is noted in the decision register. The pure-read variant is not built.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a read that can fail on a write is a reliability defect, not a security one; losing the prune once is harmless [INF].
- Walter Fontaine [SME]: an audit event emitted by a GET is documented behaviour, not hidden [INF].

## Acceptance

### L-UX1-L4-AC1: Parallel reads never fail

- **Given** a user whose recents list holds an asset they can no longer open
- **When** two GET /me/recents requests run in parallel
- **Then** both answer 200 with the filtered list and neither answers 412

### L-UX1-L4-AC2: Existing contract holds

- **Given** the test `Recents_GivenAssetNoLongerInScope_WhenRead_ThenNoLongerOpenableAssetDropped`
- **When** it runs after the change
- **Then** it passes unchanged: the dropped id is gone from storage after one read

### L-UX1-L4-AC3: A failed prune is retried by the next read

- **Given** a prune write that fails with a concurrency error
- **When** the next read runs
- **Then** the list is pruned and stored, and no error was shown to the user at any point

## Out of scope here

Not in scope / deferred: making the endpoint a pure read (would change the pinned test and docs\security\tenancy-and-isolation.md) [V leads.md 2.2].

## Open questions

- None.

## Test notes

backend integration: parallel reads; pinned test unchanged.

## Closure (Run 2, Round A)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit 2ca7508 on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red before the change. Disposition: resolved, verified by automated tests and the Round A E2E on the Developer stack; lines marked live-auth-owed are not yet exercised live.

- AC1: integration UXL4_AC1_AC3_GivenRecentNoLongerOpenable_WhenTwoReadsRace_ThenBoth200FilteredAndDroppedFromStorage (red before: 412).
- AC2: RecentsTests.Recents_GivenAssetNoLongerInScope_WhenRead_ThenNoLongerOpenableAssetDropped unchanged and green.
- AC3: same test as AC1 (the final read finds the dropped id gone from storage). The audit event on a read that dropped something remains (decision register R2-03).
