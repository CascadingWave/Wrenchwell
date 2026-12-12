---
id: AST-22
title: "Meters with units, source, history"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A24", "PLT-34"]
owner-overlap: "PMS-20 owns meters; AST-22 and PLT-34 reference it (panel review 1 section 3)"
screens: ["scr-ast-asset-detail"]
components: []
---

# AST-22 - Meters with units, source, history

## Requirement

**Meters** on an asset with units, source and history (see PMS-20)

Priority and source tags in the BR file: Must; CMP 4/4. Open-question column: none.

Cross-reference PMS-20 (verbatim): **Meter readings:** entry by mobile, manual form, CSV or API; units; source; history; rollover handling; outlier flag.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: numeric(18,4); observed_at and received_at both kept; a decrease is flagged and needs a reason; replacement starts a new epoch; corrections are superseding rows (Consult_Anil_Raman s4, s8) [V]

## Acceptance

**Scenario 1: Add a meter with a unit**
- Given an asset
- When a user adds a meter with unit hours and kind cumulative
- Then the meter is saved and its unit is fixed once readings exist

**Scenario 2: Decrease flagged (negative)**
- Given a cumulative meter at 1200 h
- When a reading of 1100 h arrives
- Then it is flagged 'decrease', is not current until a reason (rollover, replaced, correction) is given, and a data-quality item is created

**Scenario 3: Idempotent repost**
- Given a reading with source reference R1
- When the same reading is posted again
- Then one row exists and the second call returns the first

**Scenario 4: Out of order (edge)**
- Given readings at 08:00 and 10:00
- When a reading observed at 09:00 arrives last
- Then it is inserted in order and the current value is still the latest observed

**Scenario 5: Future reading refused (negative)**
- Given now is 10:00
- When a reading observed one day ahead arrives
- Then it is rejected beyond the skew tolerance and not clamped

**Scenario 6: Meter replacement**
- Given a meter with readings
- When Replace meter is used
- Then a new epoch starts and total life continues

**Scenario 7: Another organization gets 404**
- Given A meter or reading exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Rollover handling on PM triggers (PMS-20, S3)
- Live sensor triggers (DB5)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Unit conversion is not offered; changing a unit means a new meter [INF]

## Test notes

backend: reading rules. api: idempotency and CSV (PLT-34). e2e: Meters tab.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence MeterTests.AST22_S1_GivenAsset_WhenMeterAddedWithUnitHours_ThenSavedAndUnitFixedOnceReadingsExist; MeterTests.AST22_S1_GivenInvalidMeter_WhenAdded_ThenRefusedAndNothingWritten
- S2: evidence MeterRulesTests.AST22_S2_GivenCumulativeAt1200_When1100Arrives_ThenDecreaseFlagged; MeterTests.AST22_S2_GivenCumulativeAt1200_When1100Arrives_ThenFlaggedNotCurrentAndDataQualityItem; MeterTests.AST22_S2_GivenDecrease_WhenReasonIsReplaced_ThenNewEpochAndLifetimeContinues
- S3: evidence MeterTests.AST22_S3_GivenReadingWithSourceRef_WhenPostedAgain_ThenOneRowAndSecondCallReturnsFirst
- S4: evidence MeterRulesTests.AST22_S4_GivenReadingsAt8And10_When9FitsBetween_ThenNormal; MeterRulesTests.AST22_S4_GivenReadingsAt8And10_When9IsAboveTheLater_ThenConflict; MeterTests.AST22_S4_GivenReadingsAt8And10_When9ArrivesLast_ThenInOrderAndCurrentIsLatest
- S5: evidence MeterTests.AST22_S5_GivenNow_WhenReadingObservedOneDayAhead_ThenRejectedAndNotClamped
- S6: evidence MeterRulesTests.AST22_S6_GivenReplacement_WhenNextOffsetComputed_ThenTotalLifeContinues; MeterTests.AST22_S6_GivenMeterWithReadings_WhenReplaced_ThenNewEpochAndTotalLifeContinues
- S7: evidence MeterIsolationTests.AST22_S7_GivenMeterTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses; MeterIsolationTests.AST22_S7_GivenOrgBMeter_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
