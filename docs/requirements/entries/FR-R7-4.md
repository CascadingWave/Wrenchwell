---
id: FR-R7-4
title: "One rule for own versus delegated grants; the deprecation instant confirmed"
module: "Access / Imports / Locations / Assets / Api pipeline"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); ruling 9, CSE-R7-G4-12, K365"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-4 - One rule for own versus delegated grants; the deprecation instant confirmed

## Requirement

(a) One helper decides whether a delegated grant counts: EffectiveAccess.SitesFor(key) = the own grants of that key united with the delegated grants of exactly that key (the delegated use is reported, audited on behalf of); LocationExport and AssetAccess.SitesAsync (site scoped) use it; AllSitesFilter and FirstStepsService (all-sites requirements) use EffectiveAccess.OwnSitesFor, own grants only (Orchestrator ruling RS on CSE-FR3-5). (b) The C-16 deprecation instant 2026-11-02T00:00Z is confirmed (Owner's go); the to-confirm marker is removed.

## Acceptance

### FR-R7-4-AC1: A delegated grant counts only for its verb
- **Given** a person with assets.export at site A and assets.approve delegated at every site
- **When** they export assets
- **Then** only site A is exported
- Red-first test: FixR4GrantsTests (names in the Resolution)

### FR-R7-4-AC2: One helper, used everywhere
- **Given** the four site decisions
- **When** the structural check reads the source
- **Then** the two site-scoped decisions call SitesFor, the two all-sites decisions call OwnSitesFor, and none reads Grants or OwnGrants directly
- Red-first test: Run7FixR4Tests, FixR4GrantsUnitTests (names in the Resolution)

### FR-R7-4-AC3: A delegation never meets an all-sites requirement (ruling RS, CSE-FR3-5)
- **Given** a user with no own records.approve or checklists.approve who holds those verbs by delegation on all sites
- **When** they release a legal hold, approve a purge policy, approve a retention proposal or publish a checklist version
- **Then** each is refused 403 and nothing changes, while the same delegate still approves at the delegated site where the check is site scoped; AllSitesFilter and the first steps check use EffectiveAccess.OwnSitesFor
- Red-first test: FixR4OwnGrantsTests, FixR4OwnGrantsUnitTests (qa27), Run7FixR4Tests FR_R7_4 (amended)

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. SitesFor (named sites only) for site-scoped decisions, OwnSitesFor for every organization-wide requirement (ruling RS); deprecation instant confirmed: a783ab9, 48f63a6, 53e092f; tests FixR4GrantsTests, FixR4GrantsUnitTests, FixR4OwnGrantsTests, FixR4OwnGrantsUnitTests, FixR5ReviewUnitTests REV_5_*, FixR6LastUnitTests LAST_A_*, Run7FixR4Tests FR_R7_4_*.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
