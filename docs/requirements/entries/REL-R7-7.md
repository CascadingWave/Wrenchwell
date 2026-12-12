---
id: REL-R7-7
title: "Whole-core security review fix round (placeholder: High and Medium findings at the stable head)"
module: "Release hardening (all modules)"
priority: Must
phase: run7
slice: S6
status: Open
source: "scope.md 1C, section 6 lean 3 (the whole-core review runs once at a stable head after workstream A, then deltas; budget the cost, Run 5 reviews cost about 12.7 USD), section 8 (open security findings carried); item_list.md REL-R7-7; Runs/Run6 Gate 5 report section 2 (security findings carried)"
parent: "Workstream C, round R4. Findings are ADDED to this entry by the orchestrator after its /security-review at the stable head."
decisions: ["scope section 0 (open security findings never stop the run)", "never close a finding by deleting the check (lean 2)", "smallest change (lean 4)"]
owner-overlap: "CO-R7 security leads (CO-R7-7, -10, -14, -15), REL-R7-3 and REL-R7-4 (structural proof), the Run 6 carried findings list"
screens: []
components: ["the fixes the review demands (unknown until the review)", "docs/security/ (findings and dispositions)"]
---

# REL-R7-7 - Whole-core security review fix round

## Requirement

This entry is a container. After workstream A and the Run 7 features are stable, the orchestrator runs `/security-review` over the WHOLE repository (not a delta). Every finding is recorded in `docs/security/` with severity, location, reproduction, suggested fix and disposition. Rule: every High and every Medium is FIXED in this entry (red-first test, then the smallest change); Lows and Plausible leads are carried with a written lean (fix next run, accept, or false positive with the reason). The review runs once at the stable head; later commits get delta reviews only. A fix never removes a check, weakens a permission or a tenant filter, or raises a limit; a fix that needs a migration uses M077 or later.

Known inputs to start from (so the review is not blind; these are carried, not conclusions): the Run 6 Gate 5 section 2 carried list, the CO-R7 security leads, and the Run 7 B surface that the whole-core review must look at hardest: users import (RB-1 to RB-8: invitations, ceiling, token handling, mail), column mapping (RB-13: redaction by renaming), the three new exports (RB-12), queued report exports (RB-16: rights at run and at download, file access), location labels and the first-steps read (RB-10, RB-14).

Sub-entries are created as `REL-R7-7a`, `7b`, and so on, one per finding or cluster, with the Given/When/Then of the finding; each is red-first. The count and cost are reported in the Gate 5 package.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: the review's value is the fixes landing before the draft PR is read by a person [INF].
- No external penetration test or certification is claimed [V scope section 8].

## Acceptance

### REL-R7-7-AC1: Red test per finding
- **Given** each High or Medium finding
- **When** the fix is built
- **Then** a test that fails on the pre-fix head and passes on the fixed head exists and is named in the finding's disposition

### REL-R7-7-AC2: Dispositions complete
- **Given** the review report
- **When** the Gate 5 package is assembled
- **Then** every finding has a severity, location, disposition (fixed with commit, carried with lean, or false positive with reason), no High or Medium is open, and the carried list is in the package section "Security findings carried"

### REL-R7-7-AC3: No weakening
- **Given** the diff of the fix round
- **When** the check-count guard of REL-R7-2-AC3 runs
- **Then** no permission attribute, audit write or tenant guard count decreased without a named reason

### REL-R7-7-AC4: Regression at the final head
- **Given** the fixes
- **When** the one full regression at Gate 4 runs
- **Then** backend, frontend, E2E and structural suites are green and the isolation suite with its negative control passes

### REL-R7-7-AC5: Review head equals PR head
- **Given** the last reviewed head
- **When** the draft PR is opened
- **Then** the PR head equals the last reviewed head (a delta review covers any later commit) and the review costs are listed

## Permissions

None added by the entry; fixes follow their findings.

## Blast radius

Unknown until the review; each fix states its own. Risk Medium.

## Screens

Unknown until the review.

## Out of scope here

Features, refactors, external penetration tests, the hardening of products outside this repository.

## Open questions

- Review budget (Run 5 about 12.7 USD for a delta; a whole-core review costs more; the orchestrator sets it).

## Test notes

red-first per finding; the whole regression runs once at Gate 4.
