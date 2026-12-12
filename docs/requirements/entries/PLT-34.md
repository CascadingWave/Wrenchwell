---
id: PLT-34
title: "Meter and sensor readings through the API and CSV"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DB5", "A24", "A21"]
owner-overlap: "References. PMS-20 owns meters; PLT-31 owns the CSV framework [V cmms-panel-review-01 s3]."
screens: ["scr-ast-import-list", "scr-ast-import-wizard"]
components: []
---

# PLT-34 - Meter and sensor readings through the API and CSV

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: DEC DB5; SME:AR; open question: none):

> **Meter and sensor readings** arrive through the API and CSV (DB5)

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman: 'What time are you using?' observed_at (device) and received_at (server) are separate; idempotency on (meter, observed_at, source_ref); a decreasing cumulative reading is flagged and needs a reason; replacement starts a new meter epoch [V arch_decisions_brief amendments A24].
- Priya Nair: a service-account key scoped to readings submits via API [V spec fn-ntf-reading-api].

## Acceptance

### PLT-34-AC1: Idempotent API submission

- **Given** a service account with a reading scope
- **When** it posts readings with observed time and source reference, and posts the same reading again
- **Then** each is stored once; the repeat returns the existing reading and the batch response lists accepted, duplicate or rejected with reasons

### PLT-34-AC2: Future time rejected

- **Given** a reading with observed time beyond the tolerance in the future
- **When** it is posted
- **Then** it is rejected and flagged

### PLT-34-AC3: Decreasing cumulative reading

- **Given** a meter with previous cumulative value 500
- **When** a reading of 400 is posted
- **Then** it is stored flagged 'decrease' and is not the current value until a reason is given

### PLT-34-AC4: CSV import

- **Given** a readings CSV with a valid row, a duplicate row and a bad unit
- **When** it goes through the import wizard with dry run
- **Then** the dry run reports the three outcomes using the same code as commit, the commit follows the all-or-nothing default or skip-bad-rows option, and the error file is the same CSV plus an error column

### PLT-34-AC5: Wrong scope or organization (negative)

- **Given** a key without the reading scope, and a meter id of another organization
- **When** each posts a reading
- **Then** 403 for the missing scope and 404 for the other organization

### PLT-34-AC6: Corrections supersede (edge)

- **Given** a wrong reading corrected
- **When** the correction is made
- **Then** a superseding row exists and the original remains with audit

## Out of scope here

Sensor streaming protocols (MQTT etc.); PM triggers from meters (S3); webhooks.

## Open questions

- Tolerance for future observed times and clock skew defaults.

## Test notes

api: submission semantics. backend: idempotency and flagging. e2e: CSV wizard with the readings template.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence MeterTests.PLT34_AC1_GivenBatch_WhenPostedTwice_ThenStoredOnceAndOutcomesListed; ServiceAccountTests.PLT34_AC1_GivenServiceAccountWithReadingScope_WhenPostingTwice_ThenStoredOnceAndAttributed
- AC2: evidence MeterTests.AST22_S5_GivenNow_WhenReadingObservedOneDayAhead_ThenRejectedAndNotClamped (the MeterTests class names PLT-34 AC2)
- AC3: evidence MeterRulesTests.AST22_S2_GivenCumulativeAt1200_When1100Arrives_ThenDecreaseFlagged
- AC4: evidence MeterImportTemplateTests.PLT34_AC4_GivenBadReadingRows_WhenApplied_ThenErrorsByColumnAndWarnings; MeterImportTemplateTests.PLT34_AC4_GivenImporterOutsideSite_WhenRowApplied_ThenErrorAndNothingWritten
- AC5: evidence MeterIsolationTests.AST22_S7_GivenOrgBMeter_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
- AC6: evidence MeterTests.PLT34_AC6_GivenWrongReading_WhenCorrected_ThenSupersedingRowAndOriginalRemains
- Note: Reading scope = meters.create + meters.view (R6c; ruling asked of the Orchestrator).
