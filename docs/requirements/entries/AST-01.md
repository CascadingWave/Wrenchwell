---
id: AST-01
title: "Location tree: site, building, floor or area, room"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A2", "A3", "A22", "A23", "DC1"]
owner-overlap: "AST-01 owns the location tree; PLT-11 owns site scope of permissions (panel review 1 section 3)"
screens: ["scr-ast-location-list", "scr-ast-location-add", "scr-ast-location-detail", "ref-ast-location-types"]
components: []
---

# AST-01 - Location tree: site, building, floor or area, room

## Requirement

A **location tree** (site, building, floor or area, room; depth set by the licensee). Every site has an address, coordinates, a time zone and an optional contact

Priority and source tags in the BR file: Must; CMP 4/4 stated; SME:AR, RT. Open-question column: DC1.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: one self-referencing location table; node types are a licensee-configurable label list; depth unlimited in the schema with a soft warning above about 8; moving a location must not rewrite history (Consult_Anil_Raman s1, s3) [V]
- Rosalie Thibodeaux [SME]: browsing depth costs taps, keep depth optional (Consult_Rosalie_Thibodeaux s5, s7) [V]

## Acceptance

**Scenario 1: Create a site with required fields**
- Given an administrator on Add location with type site
- When the administrator saves a site with name, address, coordinates and time zone, and no contact
- Then the site is created, the contact stays empty, the site shows its time zone by name, and one audit event records who, when and the new values

**Scenario 2: Site without a time zone is rejected (negative)**
- Given an administrator creating a site
- When the time zone is left empty and the administrator saves
- Then save is refused with an inline field error on time zone and nothing is written

**Scenario 3: Build the chain to the licensee's depth**
- Given a site and a node-type list set by the licensee to building, floor and room
- When the administrator adds a building under the site, a floor under the building and a room under the floor
- Then each node shows its parent, the tree displays all four levels, and a node type added later by the licensee is usable without a code change

**Scenario 4: Move a building keeps history (edge)**
- Given a building with floors and rooms, and asset events recorded earlier at its rooms
- When the building is moved to another site
- Then descendants appear under the new site, earlier events still report the location at the time, and one audit event is written on the building, not one per descendant

**Scenario 5: Move target is a descendant (negative)**
- Given a building with a floor beneath it
- When the building is moved under its own floor
- Then the move is refused as a cycle and the tree is unchanged

**Scenario 6: Another organization gets 404**
- Given A location exists in organization A and a user signed in to organization B
- When the user requests /locations/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Map view of sites (AST-27, not built)
- Site-scoped permissions themselves (PLT-11)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- DC1 two linked trees is the working default; confirm with a practitioner whether a depth warning at about 8 suits them [INF]

## Test notes

backend: hierarchy service, cycle check, closure table maintenance. api: create, move, 404 across organizations. e2e: add a site and building, move it.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence LocationTreeTests.AST01_AC1_AC2_GivenAdministrator_WhenAddingSite_ThenRootNodeWithZoneAndOneAuditEvent_AndNoZoneRefused
- S2: evidence LocationTreeTests.AST01_AC1_AC2_GivenAdministrator_WhenAddingSite_ThenRootNodeWithZoneAndOneAuditEvent_AndNoZoneRefused
- S3: evidence LocationTreeTests.AST01_AC3_GivenLicenseeNodeTypes_WhenBuildingChain_ThenFourLevelsAndLaterTypeUsable
- S4: evidence LocationTreeTests.AST01_AC4_GivenBuildingWithHistory_WhenMovedToAnotherSite_ThenSubtreeMovesHistoryKeptOneAuditEvent
- S5: evidence LocationTreeTests.AST01_AC5_GivenBuildingWithDescendants_WhenMovedUnderOwnDescendant_ThenRefusedAsCycleAndTreeUnchanged
- S6: evidence StructureIsolationTests.PLT09_GivenOrganizationB_WhenAUsesItsIdsThroughApi_Then404AndNoWrite

## Run 9 wording amendment (AM-16)

Amended text (AM-16, Run 9; docs/requirements/run9-amendment-log.md): "The site time zone is effective-dated: a change is recorded with the date it takes effect, earlier results keep the zone they used, and an edit is either changed on this date or was wrong from the start with a reason (PEN-17)."

Amended by AM-16 (Run 9); history built in Run 4 (M046); edit kinds and ZoneAt by PEN-17.
