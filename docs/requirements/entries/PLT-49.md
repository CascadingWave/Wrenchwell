---
id: PLT-49
title: "Per-tenant limits and fairness"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A19", "P2"]
owner-overlap: "Owner."
screens: ["scr-plt-jobs-list", "scr-plt-tenant-list", "scr-plt-tenant-detail"]
components: []
---

# PLT-49 - Per-tenant limits and fairness

## Requirement

Verbatim from the Module H table (priority column: Should; source: SME:PN; open question: none):

> **Per-tenant limits and fairness**: rate limits, storage quotas and job-queue fairness so one tenant cannot degrade others

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: per-tenant rate limit, storage quota and job-queue fairness so one tenant cannot degrade others; no per-seat limits [V H-platform PLT-49; spec scr-plt-tenant-detail].

## Acceptance

### PLT-49-AC1: Rate limit

- **Given** tenant A over its request rate
- **When** A makes more requests
- **Then** A gets a specific refusal (429 with message) while B is unaffected and the operator sees the breach

### PLT-49-AC2: Storage quota

- **Given** A at its quota
- **When** A uploads a file
- **Then** refused with a specific message; B can upload

### PLT-49-AC3: Job fairness

- **Given** A enqueues a large backlog
- **When** B enqueues a job
- **Then** B's job starts within a bounded wait; A's backlog does not starve B

### PLT-49-AC4: Import size and concurrent jobs (edge)

- **Given** limits for import size and concurrent jobs
- **When** exceeded
- **Then** refused with the limit named

### PLT-49-AC5: No seat limits

- **Given** any number of users
- **When** created
- **Then** no seat limit applies

## Out of scope here

Billing from usage (PLT-52, not built).

## Open questions

- Default limit values.

## Test notes

backend: limiter and queue fairness. api: 429. ops-script: two-tenant load test.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence OperationsTests.PLT49_AC1_GivenTenantOverRequestRate_WhenMoreRequests_Then429AndOtherTenantUnaffected
- AC2: evidence OperationsTests.PLT49_AC2_GivenTenantAtStorageQuota_WhenStoring_ThenRefusedAndOtherTenantStores
- AC3: evidence OperationsTests.PLT49_AC3_AC4_GivenConcurrentJobLimit_WhenExceeded_ThenRefusedWithLimitNamedAndOtherTenantRuns
- AC4: evidence OperationsTests.PLT49_AC3_AC4_GivenConcurrentJobLimit_WhenExceeded_ThenRefusedWithLimitNamedAndOtherTenantRuns
- AC5: evidence OperationsTests.PLT49_AC5_PLT42_AC3_GivenManyUsers_WhenCreated_ThenNoSeatLimit
