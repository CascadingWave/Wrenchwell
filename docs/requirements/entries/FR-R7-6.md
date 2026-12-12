---
id: FR-R7-6
title: "Re-verify rulings 1 to 4 and 6 after the fix round"
module: "Users import, closeout, records, reports, retention"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); rulings 1-4, 6"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-6 - Re-verify rulings 1 to 4 and 6 after the fix round

## Requirement

No build change: after FR-R7-1..5, 7 and 8, the suites of the users import (pending invitations only, grant ceiling, no link stored, limits), the closeout second approver, the org-wide records writes (OnAllSites), the cost and price disclosure rules and the retention items run green; their counts are listed in dev_status.

## Acceptance

### FR-R7-6-AC1: The rulings still hold
- **Given** the fix round's final code
- **When** their suites run
- **Then** they are green
- Red-first test: R3UsersImportTests, CloseoutSettingsApprovalTests, Records, Run7 FixR1/FixR2, Run6 report cost tests, Retention

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. Rulings 1 to 4 and 6 re-verified green in the targeted runs of fix round 3 (counts in dev_status) and again in the full regression.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
