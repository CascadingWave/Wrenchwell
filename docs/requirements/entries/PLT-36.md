---
id: PLT-36
title: "Configuration, not code, with a change log"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A9", "A5"]
owner-overlap: "Owner."
screens: ["scr-plt-configchange-list", "ref-plt-config-lists", "ref-plt-custom-fields", "ref-plt-numbering"]
components: []
---

# PLT-36 - Configuration, not code, with a change log

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: CMP 4/4; SME:PN, MD; open question: none):

> Statuses, priorities, work order types, reasons, categories, custom fields, templates and numbering are **configuration, not code**, changed by an admin with a change log

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix: priorities, types and reasons differ by site; the admin changes them without a release [SME].
- Walter Fontaine: a value in use is made inactive, never deleted; every change has an admin note and links to the audit event [V spec ref-plt-config-lists, scr-plt-configchange-list].

## Acceptance

### PLT-36-AC1: Change is logged

- **Given** an admin changes a list value, a custom field, a numbering sequence, a template and a setting
- **When** each is saved
- **Then** one configuration change entry exists per change with who, when, summary and the admin's note, linking to the audit event with old and new values

### PLT-36-AC2: Value in use cannot be deleted

- **Given** a list value used by records
- **When** an admin tries to remove it
- **Then** it can only be made inactive and records keep showing it

### PLT-36-AC3: System-defined values are protected

- **Given** the system value 'disposed' (terminal)
- **When** an admin tries to remove or change its meaning
- **Then** refused

### PLT-36-AC4: Custom field rules

- **Given** a custom field with values
- **When** an admin changes its data kind, then retires the field
- **Then** the kind change is refused; retire makes it inactive and values stay; a regulatory fact the product itself needs is not offered as a custom field

### PLT-36-AC5: Numbering never reuses

- **Given** a numbering sequence at 0042
- **When** the prefix is changed
- **Then** only future numbers change and no number is ever reused

### PLT-36-AC6: Meter unit with readings (edge)

- **Given** a meter unit with readings
- **When** the unit is edited
- **Then** refused

### PLT-36-AC7: Isolation (negative)

- **Given** B's list values
- **When** A's admin requests them
- **Then** 404; A's changes never alter B

## Out of scope here

Work order types, priorities and statuses lists consumed by S2; they register into this mechanism later.

## Open questions

- Which settings require an admin note versus optional note.

## Test notes

api: CRUD and change-log. backend: protection rules. e2e: list maintenance screens.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence ConfigurationDataTests.PLT36_AC1_AC2_GivenListValueChanges_WhenSaved_ThenLoggedAndOnlyMadeInactive; SettingsTests.PLT45_AC2_GivenIdleTimeoutChange_WhenSaved_ThenChangeLogEntryAndAuditEvent
- AC2: evidence ConfigurationDataTests.PLT36_AC1_AC2_GivenListValueChanges_WhenSaved_ThenLoggedAndOnlyMadeInactive
- AC3: evidence ConfigurationDataTests.PLT36_AC3_GivenSystemValueDisposed_WhenRemovingOrChangingMeaning_ThenRefused
- AC4: evidence ConfigurationDataTests.PLT36_AC4_GivenCustomFieldWithValues_WhenKindChangedAndRetired_ThenRefusedAndValuesStay
- AC5: evidence ConfigurationDataTests.PLT36_AC5_GivenParallelAllocations_WhenAllocating_ThenDistinctAndConsecutive; ConfigurationDataTests.PLT36_AC5_GivenSequenceAt42_WhenPrefixChanges_ThenOnlyFutureNumbersChange
- AC6: evidence ConfigurationDataTests.PLT36_AC6_GivenMeterUnitWithReadings_WhenEdited_ThenRefused
- AC7: evidence ConfigurationDataTests.PLT36_AC7_GivenOrganizationBValues_WhenAdminARequests_Then404AndUnchanged
