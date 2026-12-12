---
id: FR-R7-3
title: "Domain rule 3 names the delete exceptions and the join-table exemptions"
module: "Podium domain rules / audit registration"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); ruling 8, REL-R7-3, CSE-R7-G4-10"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-3 - Domain rule 3 names the delete exceptions and the join-table exemptions

## Requirement

docs/podium/domain-rules.md rule 3 (Scott approved editing this rule for this purpose only) names the hard-delete exceptions of configuration and scratch rows (ClientOperations, Restrictions, AssetClassService, LocationTypeService, SiteCalendarService, the closure tables) and the eight person and work join tables exempted from their own retention record type in docs/audit/table-registration.md; every other rule is unchanged and the two documents name the same list.

## Acceptance

### FR-R7-3-AC1: Rule 3 names the list
- **Given** domain-rules.md and table-registration.md
- **When** the structural test reads both
- **Then** rule 3 names every exception and the eight tables, the same list as table-registration.md, and every other rule is unchanged
- Red-first test: Run7FixR4Tests (names in the Resolution)

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. Domain rule 3 names its exceptions (only rule 3 changed): a783ab9; tests Run7FixR4Tests FR_R7_3_*.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
