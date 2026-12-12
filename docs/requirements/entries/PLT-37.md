---
id: PLT-37
title: "Pack content as data"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A9", "D9", "D10"]
owner-overlap: "Owner. PLT-23 reads retention defaults from it."
screens: ["ref-plt-pack-content", "ref-plt-rule-sets", "scr-aud-policy-list", "scr-aud-policy-detail"]
components: []
---

# PLT-37 - Pack content as data

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: STK (no regulatory numbers in code); REG (rules change, for example 396.3 amended July 21, 2026); open question: none):

> **Pack content as data**: inspection templates, deadline clocks, retention defaults and thresholds carry a version, a source citation and effective dates, and can be updated without a code release

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: versions carry a source citation and effective dates; approved versions are immutable and a change creates a new version; records created under an older version are unaffected [V spec ref-plt-rule-sets, ref-plt-pack-content].
- Stack rules: a structural test fails on literal regulatory thresholds in code [V Wrenchwell_Stack_Rules s3]. The BR cites the 396.3 amendment of July 21, 2026 as the reason rules change; I did not re-read the source regulation [U].

## Acceptance

### PLT-37-AC1: Lookup by as-of date

- **Given** a rule set with two versions with different effective dates
- **When** a value is looked up for a date in each range
- **Then** each returns the value effective on that date with unit, citation and effective dates

### PLT-37-AC2: Approved versions are immutable

- **Given** an approved version
- **When** an edit is attempted
- **Then** refused; a change creates a new version, and activating it does not change records created under the older version

### PLT-37-AC3: Dropped-in content, no release

- **Given** a new pack content version file in the configured pack folder
- **When** the application starts or reloads packs
- **Then** the content is available with version, citation and effective dates and no code release is needed

### PLT-37-AC4: Bad content refused (edge)

- **Given** a content file missing a citation or effective date
- **When** it is loaded
- **Then** it is refused with an error naming the field and existing content stays active

### PLT-37-AC5: No literal thresholds in code (structural)

- **Given** the source tree
- **When** the structural test scans
- **Then** no regulatory number or threshold literal appears outside tests and seed data; the build fails otherwise

### PLT-37-AC6: Creator cannot approve

- **Given** the rule is on and a draft created by user U
- **When** U approves it
- **Then** refused

### PLT-37-AC7: Core only in S1

- **Given** packs other than core
- **When** their content pages open
- **Then** they show 'no content installed'

## Out of scope here

Authoring the actual Food, Fleet, HVAC, Safety, Healthcare content; its legal correctness (customer counsel).

## Open questions

- Format and signing of pack files is for architecture (A9 says versioned data loaded from folder).

## Test notes

backend: as-of lookup, immutability, structural no-literal test. api: pack loader. e2e: rule set screen.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence RulesAsDataTests.PLT37_AC1_GivenLookup_WhenAnswered_ThenEffectiveDatesIncluded; RulesAsDataTests.PLT37_AC1_GivenSupersededOrgVersion_WhenLookingUpDateInItsRange_ThenItsValue; RulesAsDataTests.PLT37_AC1_GivenTwoPackVersions_WhenLookingUpByAsOfDate_ThenValueUnitCitationOfThatVersion
- AC2: evidence RulesAsDataTests.PLT37_AC1_GivenSupersededOrgVersion_WhenLookingUpDateInItsRange_ThenItsValue; RulesAsDataTests.PLT37_AC2_AC6_GivenOrgDrafts_WhenApprovedAndEdited_ThenCreatorRefusedApprovedImmutableAndSuperseded
- AC3: evidence RulesAsDataTests.PLT37_AC3_GivenDroppedInContentFile_WhenFolderLoaded_ThenPackAndRuleSetListed
- AC4: evidence RulesAsDataTests.PLT37_AC4_GivenContentFileMissingField_WhenLoaded_ThenRefusedNamingFieldAndExistingContentStays
- AC5: evidence RuleGovernedLiteralTests.PLT37_AC5_GivenRuleGovernedMethodWithLiteral5_WhenScanned_ThenFlagged; RuleGovernedLiteralTests.PLT37_AC5_GivenSourceTree_WhenScanningRuleGovernedMembers_ThenNoThresholdLiterals
- AC6: evidence RulesAsDataTests.PLT37_AC2_AC6_GivenOrgDrafts_WhenApprovedAndEdited_ThenCreatorRefusedApprovedImmutableAndSuperseded
- AC7: evidence PackSwitchTests.PLT12_AC5_GivenPackWithoutContent_WhenContentOpens_ThenEmptyNotError

## Run 9 wording amendment (AM-12)

Amended text (AM-12, Run 9; docs/requirements/run9-amendment-log.md): "Pack content as data also covers record types with their fields, status list, regulated flag and signature level (PEN-13), signature meanings and ordered slots (PEN-20), retention floors with their source citation (PEN-15), required-item lists for audit packets (PEN-48) and qualification requirements (PEN-30); like the rest of pack content these carry a version, a source citation and effective dates."

Extended by AM-12 (Run 9); built by PEN-13, PEN-15, PEN-20, PEN-30, PEN-48.
