---
id: FR-R7-1
title: "Clear the stored content of expired queued report exports (sweep, legal holds respected)"
module: "Reporting / Files"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); ruling 5, CSE-R7-G4-04"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-1 - Clear the stored content of expired queued report exports (sweep, legal holds respected)

## Requirement

A Worker sweep (every organization cycle, after the expiry sweep) clears the stored FILE CONTENT of queued report exports expired for at least rule reporting.export content_clear_days (default 0) days. The bytes leave the file store; app.file_object keeps its row with content_cleared_at (M082, set once); the request row and every audit event stay. An export under an active legal hold (record type report_export) is skipped. One reporting.export.content_cleared audit event per sweep that cleared something, counts only. The download of an expired export answers 410 export_expired before and after. The code comments that said the retention engine purges the file are corrected.

## Acceptance

### FR-R7-1-AC1: Content cleared, row kept, one counts-only event
- **Given** an export expired content_clear_days ago
- **When** the sweep runs
- **Then** its bytes are gone, content_cleared_at is set, the request row is unchanged, one reporting.export.content_cleared event carries counts only, the download answers 410
- Red-first test: FixR4Tests.FR_R7_1_GivenExpiredExport_WhenSwept_ThenContentClearedRowKeptAndOneCountOnlyEvent

### FR-R7-1-AC2: A legal hold is respected
- **Given** two expired exports, one under an active legal hold
- **When** the sweep runs
- **Then** only the other one is cleared and counted
- Red-first test: FixR4Tests.FR_R7_1_GivenOneExpiredExportUnderLegalHold_WhenSwept_ThenHeldKeptAndNotCounted

### FR-R7-1-AC3: Idempotent, and rule data for the age
- **Given** a cleared export, and content_clear_days 3
- **When** the sweep runs again, and an export expired 1 then 4 days ago is swept
- **Then** nothing more and no new event; cleared only after the 3 days
- Red-first test: FixR4Tests.FR_R7_1_GivenAlreadyCleared_WhenSweptAgain_ThenNothingMoreAndNoNewEvent, FR_R7_1_GivenContentClearDays3_WhenExpiredOneThenFourDaysAgo_ThenClearedOnlyAfterTheDays

### FR-R7-1-AC4: Ready exports untouched (sibling)
- **Given** a ready export
- **When** the sweep runs
- **Then** its content stays
- Red-first test: FixR4Tests.FR_R7_1_GivenReadyNotExpiredExport_WhenSwept_ThenContentKept

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. Content sweep (M082, M083, two phases, holds and retention stamp respected): fixes 48f63a6 and 53e092f; tests FixR4Tests FR_R7_1_*, FixR4CseTests CSE_FR3_4a/4b/6/8, FixR5ReviewTests REV_4_*, FixR6LastTests LAST_C_*, LAST_D_*.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
