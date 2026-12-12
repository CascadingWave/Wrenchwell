---
id: PLT-42
title: "Licence terms contractual; no enforcement"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH6"]
owner-overlap: "Owner."
screens: ["scr-plt-about"]
components: []
---

# PLT-42 - Licence terms contractual; no enforcement

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: SME:PN; open question: DH6):

> Licence terms are contractual; **no licence enforcement** mechanism in version one

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: no licence check means no phone-home, consistent with PLT-04 [V H-platform PLT-04, PLT-42].

## Acceptance

### PLT-42-AC1: No licence UI

- **Given** About and settings screens
- **When** they are inspected
- **Then** no licence key, expiry, activation field or licensee limit is present

### PLT-42-AC2: No licence code path

- **Given** the source and the network capture
- **When** a scan and a run with no egress are done
- **Then** no licence check, expiry logic or activation call exists; the product runs indefinitely with the clock set years ahead

### PLT-42-AC3: No per-seat limits (edge)

- **Given** creation of users beyond any arbitrary count
- **When** users are created
- **Then** no seat limit is enforced (P2)

## Out of scope here

Contract terms (the Orchestrator's).

## Open questions

- None.

## Test notes

backend: structural scan. e2e: About screen. ops-script: clock-forward run.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence OperationsTests.PLT05_AC1_PLT42_AC1_GivenAnyUser_WhenAboutOpened_ThenIdentityShownWithoutLicenceFields
- AC2: evidence NoEgressAndNoLicenceTests.PLT42_AC2_GivenLicenceCheckAndPhoneHome_WhenScanned_ThenFlagged; NoEgressAndNoLicenceTests.PLT42_AC2_GivenSource_WhenScanned_ThenNoLicenceCodePathAndNoPhoneHome
- AC3: evidence OperationsTests.PLT49_AC5_PLT42_AC3_GivenManyUsers_WhenCreated_ThenNoSeatLimit
