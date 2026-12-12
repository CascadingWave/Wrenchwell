---
id: PLT-47
title: "Offboarding: export, then keep or purge"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["D10", "D10a", "A8"]
owner-overlap: "Owner. PLT-23 purge rules; PLT-41 export."
screens: ["scr-plt-tenant-detail", "scr-aud-purge-list", "scr-aud-purge-detail"]
components: []
---

# PLT-47 - Offboarding: export, then keep or purge

## Requirement

Verbatim from the Module H table (priority column: Should; source: SME:PN, WF; DEC D10; open question: none):

> **Offboarding**: on end of service the tenant's export is delivered, then data is kept or purged by contract and retention rules (D10), with a purge record; nothing is purged inside a retention period or legal hold

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: offboarding with holds or unexpired records delivers the export, but purge refuses held or unexpired records; the tenant purge writes a record to a platform-level ledger that survives the tenant [V Consult_Walter_Fontaine s1, s7 item 9].
- Priya Nair: backups may still contain purged data; state it [V Consult_Priya_Nair s7].

## Acceptance

### PLT-47-AC1: Export first

- **Given** offboarding started for a tenant
- **When** keep-or-purge is attempted before the export is delivered
- **Then** refused until the export is produced and its delivery recorded

### PLT-47-AC2: Purge refuses protected records

- **Given** a tenant with records under legal hold and records inside retention
- **When** a purge is requested
- **Then** those records are refused, the rest follows the approved policy, and a purge record is written (what, count, rule version, approver, time, manifest hash)

### PLT-47-AC3: Keep is the default (edge)

- **Given** no purge decision
- **When** time passes
- **Then** data is kept and nothing is purged silently

### PLT-47-AC4: Ledger survives

- **Given** a purged tenant
- **When** the platform ledger is read
- **Then** it holds the purge record with no tenant business content

### PLT-47-AC5: Operator cannot read content (negative)

- **Given** an operator running offboarding
- **When** they open tenant records
- **Then** denied

## Out of scope here

Contract terms for data return; backup purge.

## Open questions

- Who approves tenant-level purge: the tenant's named role and the operator both?

## Test notes

backend: purge guard. ops-script: offboarding run. api: state machine. e2e: tenant detail.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence OffboardingTests.PLT47_AC1_AC3_GivenOffboarding_WhenKeepOrPurgeBeforeDelivery_ThenRefusedAndKeepPurgesNothing
- AC2: evidence OffboardingTests.PLT47_AC2_AC4_GivenHeldAndRetainedRecords_WhenPurged_ThenRefusedRestPurgedLedgerKeepsReference
- AC3: evidence OffboardingTests.PLT47_AC1_AC3_GivenOffboarding_WhenKeepOrPurgeBeforeDelivery_ThenRefusedAndKeepPurgesNothing
- AC4: evidence OffboardingTests.PLT47_AC2_AC4_GivenHeldAndRetainedRecords_WhenPurged_ThenRefusedRestPurgedLedgerKeepsReference
- AC5: evidence OffboardingTests.PLT47_AC2_AC4_GivenHeldAndRetainedRecords_WhenPurged_ThenRefusedRestPurgedLedgerKeepsReference; OperatorRealmTests.PLT43_AC3_GivenOperatorSession_WhenCallingEveryStaffRoute_Then403AndLogged
