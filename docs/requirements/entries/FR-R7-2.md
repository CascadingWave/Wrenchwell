---
id: FR-R7-2
title: "Export count and the one ordered statement in one REPEATABLE READ snapshot"
module: "Data (protected tenant scope, approved) / every interactive streamed export"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); ruling 7 option a, CSE-R6-47"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-2 - Export count and the one ordered statement in one REPEATABLE READ snapshot

## Requirement

An additive overload AppDbContext.BeginTenantScopeAsync(org, isolation, ct, importSnapshot = null) (the existing signature and default unchanged; the Orchestrator's approval of this one change to the protected file is recorded in dev_status and the decision register). ExportPlan.BeginSnapshotAsync exports one snapshot from a READ ONLY REPEATABLE READ holder connection; the count runs in a REPEATABLE READ scope adopting it; the export audit event is written in a default transaction and committed before the first byte (no audit chain lock held across the download, CSE-FR3-1..3); the one ordered statement runs in a REPEATABLE READ scope adopting the same snapshot, so the count and the file see the same rows. Used by the interactive streamed exports of assets, locations, asset classes, stock, the automation run log and the report builder. The structural R4_02 is rewritten.

## Acceptance

### FR-R7-2-AC1: Insert or delete between count and read cannot change the file
- **Given** rows added and rows removed by another transaction right after the count
- **When** the export streams
- **Then** the file holds exactly the rows of the snapshot at the count, and the event's row count equals the file
- Red-first test: FixR4SnapshotTests (names in the Resolution)

### FR-R7-2-AC2: The event survives a walk-away
- **Given** a client that stops reading after the first bytes
- **When** the request ends
- **Then** the export event exists
- Red-first test: FixR4SnapshotTests (names in the Resolution)

### FR-R7-2-AC3: Default unchanged; source proof
- **Given** the tenant scope API and the six callers
- **When** the structural check reads the source
- **Then** the old overload keeps the default isolation, BeginSnapshotAsync opens REPEATABLE READ, and each caller begins the snapshot before its count
- Red-first test: Run6G4CseTests.R4_02 (rewritten), Run7FixR4Tests

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. One exported snapshot for count and read, event committed before the first byte, holder released per request, 503 on expiry: fixes a783ab9 and 48f63a6; tests FixR4SnapshotTests FR_R7_2_*, Run6G4CseTests R4_02, Run7FixR4Tests FR_R7_2_*, FixR4CseTests CSE_FR3_1/2, FixR5ReviewTests REV_1_*, REV_2_*.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
