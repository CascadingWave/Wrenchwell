---
id: FR-R7-5
title: "Warn when the running .NET runtime is older than 10.0.15"
module: "Hosting / Api / Worker / Background jobs page"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); ruling 10, FND-R7-0"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-5 - Warn when the running .NET runtime is older than 10.0.15

## Requirement

The machine's runtime and settings are never changed. RuntimeCheck.Evaluate compares the running runtime with 10.0.15; the API and the Worker log one warning at startup when it is older (never blocking start or readiness); GET /api/v1/jobs (organization.view) carries runtime {version, minimum, status}; the Background jobs page shows the runtime line and a warning banner when old. /healthz (public) discloses no runtime version. The release-notes line stays.

## Acceptance

### FR-R7-5-AC1: Version decision
- **Given** a running version
- **When** it is evaluated against 10.0.15
- **Then** 10.0.14 warns; 10.0.15, 10.1.0 and 11.0.0 are ok
- Red-first test: RuntimeCheckTests, FixR4UnitTests.FR_R7_5_*

### FR-R7-5-AC2: The jobs answer and page
- **Given** an administrator
- **When** they open Background jobs
- **Then** the runtime line shows, with a warning banner only when old
- Red-first test: FixR4Tests.FR_R7_5_GivenJobsAnswer_WhenRead_ThenRuntimeVersionMinimumAndStatus, jobs.fr7.spec.ts

### FR-R7-5-AC3: No public disclosure (sibling)
- **Given** anyone
- **When** they call /healthz
- **Then** no runtime field or version
- Red-first test: FixR4Tests.FR_R7_5_GivenHealthz_WhenRead_ThenNoRuntimeDisclosed

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. Runtime warning at startup, GET /jobs runtime field, Background jobs page line and banner: a783ab9; tests RuntimeCheckTests, FixR4UnitTests FR_R7_5_*, FixR4Tests FR_R7_5_*, jobs.fr7.spec.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
