---
id: AST-15
title: "Asset statuses and status history; out of service needs a reason"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A5", "A24", "D2a"]
owner-overlap: "WOM-47 owns out of service; AST-15 and PMS-14 reference it (panel review 1 section 3)"
screens: ["ref-plt-config-lists", "scr-ast-asset-detail"]
components: []
---

# AST-15 - Asset statuses and status history; out of service needs a reason

## Requirement

Asset statuses: in service, out of service (reason required, WOM-47), standby, retired, disposed. Status history is kept

Priority and source tags in the BR file: Must; SME:WF, AR; WOM-47. Open-question column: none.

Cross-reference WOM-47 (verbatim): Asset status **out of service**, set by a failed inspection or a defect report, with a required reason. Use resumes only after a recorded return-to-service sign-off by a permitted role. Out-of-service start and end are recorded automatically as downtime.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: transitions are events with reason, effective_at and recorded_at; downtime is derived from the pair; back-dating allowed with reason and audit (Consult_Anil_Raman s5) [V]
- Walter Fontaine [SME]: WOM-47 cites REG 1910.178(q)(1), 1910.119(j)(5), 396.11(a)(3) in the BR file [V BR file]; whether they apply to a customer is for counsel
- Rosalie Thibodeaux / Anil Raman [SME]: reasons are one-tap picklists (Consult_Anil_Raman s9) [V]

## Acceptance

**Scenario 1: Out of service needs a reason (negative)**
- Given an in-service asset
- When a user sets it out of service without a reason
- Then the change is refused with a field error

**Scenario 2: Downtime derived**
- Given an asset out of service from 08:00 to 14:30 by effective times
- When it is returned to service
- Then downtime shows 6.5 h derived from the two events and is never typed again

**Scenario 3: Back-dating (edge)**
- Given an out-of-service change
- When the user back-dates the effective time and gives a reason
- Then it is allowed, recorded_at is the server time, and the audit shows both times and the reason

**Scenario 4: Status history kept**
- Given an asset moved in service, standby, out of service
- When a user opens Status history
- Then each event lists from, to, reason, who, effective and recorded time

**Scenario 5: Second out of service while out (edge)**
- Given an asset already out of service
- When a user sets out of service again with a different reason
- Then it is a reason change on the open interval, not a new interval

**Scenario 6: Disposed is terminal (negative)**
- Given a disposed asset
- When a user tries to reactivate it
- Then reactivation is refused; a retired asset can be reactivated with a reason

**Scenario 7: Return-to-service sign-off is deferred**
- Given the S1 build
- When an out-of-service asset is returned to service
- Then S1 records the return event; the rule that a permitted role signs (WOM-47, D2a) is built with work orders in S2

**Scenario 8: Another organization gets 404**
- Given An asset's status exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Return-to-service sign-off role rule and failed-inspection trigger (WOM-47, S2)
- PM suspension on out of service (PMS-14)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- D2a: who may sign return to service (open in the BR file)

## Test notes

backend: status events and downtime derivation. api: transitions. e2e: change status with a reason.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetLifecycleTests.AST15_S1_S4_GivenInService_WhenOutOfServiceAndBack_ThenReasonRequiredBackdateReasonedDowntimeDerived
- S2: evidence AssetLifecycleTests.AST15_S1_S4_GivenInService_WhenOutOfServiceAndBack_ThenReasonRequiredBackdateReasonedDowntimeDerived; AssetRulesTests.AST15_S2_GivenOutOfServiceFrom8To1430_WhenDerived_Then6Point5Hours
- S3: evidence AssetLifecycleTests.AST15_S1_S4_GivenInService_WhenOutOfServiceAndBack_ThenReasonRequiredBackdateReasonedDowntimeDerived
- S4: evidence AssetLifecycleTests.AST15_S1_S4_GivenInService_WhenOutOfServiceAndBack_ThenReasonRequiredBackdateReasonedDowntimeDerived
- S5: evidence AssetLifecycleTests.AST15_S5_S6_GivenOutOfService_WhenSetAgain_ThenReasonChange_AndDisposedIsTerminal; AssetRulesTests.AST15_S5_GivenSecondOutOfService_WhenDerived_ThenOneOpenIntervalWithNewReason
- S6: evidence AssetLifecycleTests.AST15_S5_S6_GivenOutOfService_WhenSetAgain_ThenReasonChange_AndDisposedIsTerminal
- S7: deviation (D77) - deferred by the scenario's own text: the return-to-service sign-off by a permitted role (WOM-47, D2a) is built with work orders in S2; S1 records the return event; follow-on: S2 work orders; decision D77
- S8: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten

## Run 9 wording amendment (AM-15)

Amended text (AM-15, Run 9; docs/requirements/run9-amendment-log.md): "**Mothballed** is a further status, with an interval and a source; it is not downtime and is distinct from standby and out of service (PEN-38). **Standby** carries a since-date so idle time can be reported (PEN-38). The retention anchor for an appliance record (a refrigerant appliance is its own asset, linked to a vehicle by the coupling link) is its own retire event, not the vehicle's disposal date (PEN-16, PK7)."

Amended by AM-15 (Run 9); mothballed and standby since by PEN-38 (R5); anchor verified in R2 (own retire event, PK7).
