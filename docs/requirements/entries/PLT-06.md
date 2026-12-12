---
id: PLT-06
title: "Background job monitor"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A14", "PLT-27 alert path"]
owner-overlap: "Owner. PLT-27 delivers the alert."
screens: ["scr-plt-jobs-list", "scr-ntf-delivery-list"]
components: []
---

# PLT-06 - Background job monitor

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: SME:PN; open question: none):

> Background job monitor: PM generation, notification delivery, sync, imports; failures alert an admin

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: a stuck or failed job must not look like 'no failures'; unreadable source is shown as unavailable [V spec scr-plt-jobs-list].
- Priya: worker without an org context must fail closed (risk 3) [V Consult_Priya_Nair s6].

## Acceptance

### PLT-06-AC1: Failure is listed and alerted

- **Given** an import, a notification delivery, an audit chain verification and a retention job each forced to fail
- **When** the job monitor is opened by an admin
- **Then** each appears with kind, times, attempts and failure detail, and an administrator alert notification exists for each

### PLT-06-AC2: Unreadable job source

- **Given** the job store is made unreadable in a test
- **When** the monitor is opened
- **Then** it shows 'jobs unavailable', never an empty list

### PLT-06-AC3: Organization scoping (negative)

- **Given** a failed job of organization B and a platform job with no organization
- **When** an admin of organization A opens the monitor
- **Then** neither is visible and requesting B's job id returns 404

### PLT-06-AC4: Retry does not duplicate (edge)

- **Given** a failed job retried by the worker
- **When** it succeeds on retry
- **Then** one outcome record exists and the alert is cleared or marked resolved

## Out of scope here

Cross-tenant operator monitoring (PLT-50, not built); PM generation and sync jobs (later slices register into the monitor).

## Open questions

- Which job kinds register in S1 beyond import, delivery, chain verification and retention?

## Test notes

backend: job registry and alert. api: org scoping. e2e: monitor screen states.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence OperationsTests.PLT06_AC1_GivenFailedJobs_WhenMonitorOpened_ThenListedWithDetailAndAlerted
- AC2: evidence OperationsTests.PLT06_AC2_GivenUnreadableJobStore_WhenMonitorOpened_ThenUnavailableNotEmpty
- AC3: evidence OperationsTests.PLT06_AC3_GivenOtherOrganizationAndPlatformJobs_WhenOrgAOpensMonitor_ThenNeitherVisible
- AC4: evidence OperationsTests.PLT06_AC4_GivenFailedJobRetried_WhenItSucceeds_ThenOneRecordAndAlertResolved; R6dClosureTests.PLT06_AC4_GivenFailedNightlyJob_WhenRetriedFromMonitor_ThenSameRecordSucceedsAlertResolvedAndAudited
