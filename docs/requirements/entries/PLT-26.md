---
id: PLT-26
title: "Failed-login, permission-denied and admin-change events"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A7"]
owner-overlap: "Owner. PLT-22 stores the events."
screens: ["scr-idn-signin", "scr-aud-security-events"]
components: []
---

# PLT-26 - Failed-login, permission-denied and admin-change events

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: REG 21 CFR 11.300(d); SME:PN; open question: none):

> Failed-login, permission-denied and admin-change events are logged and reportable

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: lockout and failed login alerts reach administrators; no account enumeration in messages [V spec scr-idn-signin].
- Walter Fontaine: 11.300(d) is cited in the BR source column but the mapping states section 11.300 is not yet collected, so no Part 11 claim is made here [V 21cfr11 mapping header].

## Acceptance

### PLT-26-AC1: Events are captured

- **Given** a failed sign-in, a permission-denied result and an administrator change (role change)
- **When** each occurs
- **Then** each is logged as an audit event and appears in the security report with kind, time, user or source address

### PLT-26-AC2: Counts by kind and day

- **Given** several events over three days
- **When** the report is opened with a period
- **Then** counts by kind and day are correct; a period with none says 'none recorded' with the period

### PLT-26-AC3: Unreadable source

- **Given** the source is unavailable
- **When** the report opens
- **Then** it shows unavailable, not none

### PLT-26-AC4: Report export is audited

- **Given** an auditor exports the report
- **When** the export completes
- **Then** an audit event for the export exists

### PLT-26-AC5: Isolation (negative)

- **Given** events of B
- **When** A's auditor opens the report
- **Then** none of B's events appear

### PLT-26-AC6: Failed sign-in for an unknown email (edge)

- **Given** an email that matches no account
- **When** sign-in is tried
- **Then** an event is logged without revealing whether the account exists

## Out of scope here

SIEM forwarding; alert rules beyond administrator lockout alert.

## Open questions

- Retention of security events (record type) is not listed explicitly in the S1 types.

## Test notes

api: capture and report. e2e: report screen. backend: event classification.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence SecurityReportTests.PLT26_AC1_AC2_GivenSecurityEvents_WhenReportingThreeDays_ThenCountsByKindAndDay
- AC2: evidence SecurityReportTests.PLT26_AC1_AC2_GivenSecurityEvents_WhenReportingThreeDays_ThenCountsByKindAndDay
- AC3: evidence security-r6d.spec.ts: 'control: a readable source with no events says none recorded with the period, never unavailable (PLT-26 AC3)'; security-r6d.spec.ts: 'scr-aud-security-events with an unreadable source (PLT-26 AC3) (describe block)'; security-r6d.spec.ts: 'shows unavailable when the source cannot be reached at all (status 0) (PLT-26 AC3)'
- AC4: evidence SecurityReportTests.PLT26_AC4_GivenSecurityExport_WhenRequested_ThenCsvAndAuditEvent
- AC5: evidence SecurityReportTests.PLT26_AC5_GivenOrgBSecurityEvents_WhenOrgAReports_ThenNoneAppear
- AC6: evidence SecurityReportTests.PLT26_AC6_GivenUnknownEmail_WhenSigningIn_ThenLoggedWithSameResponseAsWrongPassword
- Review fix round 1 (D88, SR1): security events and their export need the grant on all sites - ExportSiteScopeTests.R6h_SR1_GivenAuditViewLimitedToOneSite_WhenSearchingOpeningOrExportingEvents_ThenForbidden
