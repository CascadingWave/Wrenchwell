---
id: REL-R7-3
title: "Audit-and-retention registration check of every table (structural test with a written exemption list)"
module: "Release hardening; Audit; Retention"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "scope.md 1C; item_list.md REL-R7-3; grounding_B.md section 2; code Data/Seed/system-seed.json record_types, docs/audit/event-catalog.md, backend/tests/Wrenchwell.Tests.Structural/Run4RoundR4Tests.cs, Run5RoundR1Tests.cs, Run5RoundR2Tests.cs, Run5RoundR4Tests.cs, Data/Migrations/Sql/*.sql (261 CREATE TABLE by grep)"
parent: "Workstream C, round R4. Runs after workstream A (CO-R7-15 and CO-R7-19 add migrations) so the list is final."
decisions: ["RS (audit, retention)", "PLT-22", "PLT-23", "conservative: a table with neither registration needs a written reason"]
owner-overlap: "CO-R7-15 (DB and audit hardening), CO-R7-19 (retention), REL-R7-4 (same table inventory), ONB-R7-8 (M076 table registers a retention record type)"
screens: []
components: ["structural test TableRegistrationTests (new)", "docs/audit/table-registration.md (the exemption list, new)", "system-seed.json record_types (REUSE)"]
---

# REL-R7-3 - Audit and retention registration of every table

## Requirement

Individual rounds assert registration for their own tables (the Run 4 and Run 5 structural tests named above); no test enumerates EVERY table (not found by "every table" in `Wrenchwell.Tests.Structural`). NET-NEW: one structural test reads the live schema (all tables of schemas `app`, `platform`, `audit` from the migrated test database, not a hand list) and, for each table, requires ONE of: (a) a retention record type in `system-seed.json` `record_types` naming the table (`"table": "app.x"`) or a follower entry; (b) a written exemption row in `docs/audit/table-registration.md` with a reason class (`reference data`, `derived or cache`, `append-only ledger kept forever`, `join row of a registered parent`, `operational scratch`). For audit: each table that holds business records is written by at least one event in `docs/audit/event-catalog.md` (an entity-type to table mapping in the test, or an explicit exemption). The test fails when a table is neither registered nor exempt, when an exemption names a table that no longer exists, and when a record type names a missing table.

Conservative rule: a table that holds person, request, work, stock, audit, file or financial records may not be exempted without a written reason and stays `purge: false` unless an existing retention policy purges it. The test never changes behaviour; fixes it demands are registrations or exemption lines, or (rarely) a new migration (M077 or later) to register data.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Walter Fontaine [SME]: "we keep everything" is not a retention policy; every table needs a rule or a stated reason [INF].
- Priya Nair [SME]: a structural test over the live schema cannot be forgotten by the next developer [INF].

## Acceptance

### REL-R7-3-AC1: Red test, an unregistered table fails the test
- **Given** a fixture table created in a scratch schema of the test database without a record type or exemption
- **When** the test runs
- **Then** it fails naming the table (negative control), and it passes on the real schema once every table is registered or exempt

### REL-R7-3-AC2: Every real table is accounted for
- **Given** the migrated schema at the Gate 4 head
- **When** the test lists tables
- **Then** each has a record type or a written exemption, the count in the test output equals the number of tables in the schema, and the exemption list is committed with reason classes

### REL-R7-3-AC3: Dangling registration fails
- **Given** an exemption row naming a dropped table, or a record type naming a missing table
- **When** the test runs
- **Then** it fails naming the entry

### REL-R7-3-AC4: Audit coverage of business tables
- **Given** the audit event catalog
- **When** the test checks each business-record table
- **Then** at least one catalog event writes against its entity type, or an exemption row states why (for example audit rows themselves, caches)

### REL-R7-3-AC5: New Run 7 tables included
- **Given** `app.report_export_request` (ONB-R7-8, M076) and the column `import_batch.column_map` (M075)
- **When** the test runs
- **Then** the new table is registered with record type `report_export` (the file purge-supported after 30 days, the row kept) and the column needs no registration

## Permissions

None.

## Blast radius

One structural test and two docs; possibly seed rows (record types) and a migration if a table must register. Risk Low.

## Screens

None.

## Out of scope here

Changing retention periods, purging anything new, audit of read access.

## Open questions

- None; the exemption reasons are reviewed at Gate 5.

## Test notes

structural over the live test database (uses the integration database fixture; follow the pattern of the isolation structural tests).

## Resolution (Run 7 Developer)

- Evidence: commit 225a2dd (harness, scale-up, baseline doc), with af16efb..0af6ee4 and d218a13 for the REL tests. Structural test Run7RoundR4RegistrationTests (QA qa15) over the live schema: 261 tables, each with a record type or a reasoned exemption in docs/audit/table-registration.md (8 person and work join tables exempted by the Developer with written reasons, ruling RS, no retention change; reasons corrected at Gate 4, CSE-R7-G4-10); dangling entries fail; audit coverage of every registered table (the Run 1, 2 and 4 events added to docs/audit/event-catalog.md from the code, 9 reasoned audit exemptions); report_export registered (AC5).
- Disposition: resolved; full regression at the Gate 4 head owed; the measured stack ran a Debug API (stated in the doc)
