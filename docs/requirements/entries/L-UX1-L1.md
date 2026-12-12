---
id: L-UX1-L1
title: "Racing first preference insert answers 409 and loses a save"
module: "Platform (PLT)"
priority: Should
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Gate5_Report_UX1 lead L1; Runs/Run2/work/leads.md section 2.1; Architecture Addendum v1 D13"
parent: "UX1 person preferences and recents (PersonPreferences.cs)"
decisions: ["D13"]
owner-overlap: "UX1 usability standard"
screens: []
components: []
---

# L-UX1-L1 - Racing first preference insert

## Requirement

Two saves of the same new preference key at the same instant both see no row and both insert; the second hits the unique index and the API answers 409 "A record with these details already exists." (a lost save and a confusing message) [V leads.md 2.1]. Decision D13: map the unique violation (23505) to ConcurrencyException (the 412 "changed by someone else, reload" path the front end already handles). The same catch applies in StoreRecents on the first recent. The unique index is not changed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a unique-index race is expected behaviour and should surface as a normal conflict, never a 5xx [INF].
- Rosalie Thibodeaux [SME]: two taps on a phone can double-send; the user should see "reload", not an error code [INF].

## Acceptance

### L-UX1-L1-AC1: Parallel first save answers 200 or 412 only

- **Given** a user with no stored preference for key K
- **When** two POSTs for K are sent in parallel
- **Then** neither answers 5xx or 409; one stores its value (200) and the other answers 200 or 412, and exactly one row exists

### L-UX1-L1-AC2: Recents first insert is silent

- **Given** a user with no recents row
- **When** two first recents are stored in parallel
- **Then** no error reaches the client, and one row exists with a valid list

### L-UX1-L1-AC3: Existing behaviour unchanged

- **Given** an existing preference with a version
- **When** a save with a stale version is sent
- **Then** it answers 412 as before

## Out of scope here

Not in scope / deferred: changing the unique index, retry loops [V leads.md 2.1].

## Open questions

- None.

## Test notes

backend integration: parallel POSTs (no 5xx); recents race.

## Closure (Run 2, Round A)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit 2ca7508 on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red before the change. Disposition: resolved, verified by automated tests and the Round A E2E on the Developer stack; lines marked live-auth-owed are not yet exercised live.

- AC1: integration PreferenceRaceTests.UXL1_AC1_GivenNoStoredPreference_WhenTwoFirstSavesRace_ThenNo5xxNo409AndExactlyOneRow (red before: 409).
- AC2: UXL1_AC2_GivenNoRecentsRow_WhenTwoFirstStoreRecentRace_ThenBoth2xxAndOneValidRow (red before: 409).
- AC3: UXL1_AC3_GivenExistingPreference_WhenSavedWithStaleVersion_Then412 (unchanged).
