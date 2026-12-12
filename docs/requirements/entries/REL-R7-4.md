---
id: REL-R7-4
title: "Tenant isolation suite and negative control over EVERY table (computed coverage, not a hand list)"
module: "Release hardening; Tenancy"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "scope.md 1C and section 7; item_list.md REL-R7-4; grounding_B.md section 2; code backend/tests/Wrenchwell.Tests.Integration/Isolation/StructureIsolationTests.cs:384 (hand-written Tables theory), RowLevelSecurityTests.cs:27-110 (NC2, NC4, NC5), CatalogGuardTests.cs, Data/Migrations/Sql/*.sql"
parent: "Workstream C, round R4. Runs last among the table-adding items (CO-R7-15, ONB-R7-8 M076) so the list is final."
decisions: ["PLT-09", "conservative: an org-owned table with no isolation test fails the build"]
owner-overlap: "REL-R7-3 (same inventory), CO-R7-15 (new migrations), ONB-R7-1, -5, -8 (new column and table), every module's own isolation class"
screens: []
components: ["TableIsolationCoverageTests (new, structural plus integration)", "StructureIsolationTests (REUSE, generate Tables from the schema)", "RowLevelSecurityTests NC4 (REUSE)", "isolation exemption list for platform tables"]
---

# REL-R7-4 - Tenant isolation over every table

## Requirement

Today: `RowLevelSecurityTests.NC4_GivenNoContext_WhenEveryOrgTableIsCounted` (:74) proves that with no tenant context every org table reads zero rows, and per-module isolation classes (NC1_ and NC2_ methods, failing negative controls) cover their tables; but `StructureIsolationTests.Tables` (:384) is a HAND-WRITTEN theory, so nothing proves each org-owned table has a cross-tenant read, write and insert test (not found by computed table coverage). The scope text says "names all 259+ tables"; by grep the migrations hold 261 `CREATE TABLE` statements across schemas (the test computes the true number).

NET-NEW: (1) a coverage test that reads every table of the migrated schema, classifies it (`org-owned` has an `org_id` column and RLS; `platform` tables are in a short written list with the operator-boundary reason; `partition children` inherit), and fails when an org-owned table is not exercised by the generic cross-tenant theory; (2) the generic theory is GENERATED from the schema (replacing the hand list as the source of `Tables`, keeping the hand statements for tables that need special inserts in an override map): for each org-owned table, as organization A's context, the read reaches none of B's rows, an UPDATE or DELETE of B's id affects zero rows, an INSERT carrying B's `org_id` is refused (42501 or WW003), and a no-context read returns zero rows; (3) a NEGATIVE CONTROL for the whole suite: a scratch copy of a table without RLS must leak and the suite must fail on it (the existing NC2 pattern, generalised); (4) the API layer: for every list endpoint class with an id route, B's id answers the same 404 body as a missing id (a sampled route matrix from the endpoint metadata, the existing `EndpointMetadataTests` inventory). The new Run 7 table `app.report_export_request` (M076) and any M075 to M077 table must be covered.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: isolation is the promise a licensee cannot check themselves; the test must grow with the schema without anyone remembering to add a line [INF].
- A hand list that misses one table is the realistic failure [INF].

## Acceptance

### REL-R7-4-AC1: Red test, a table outside the generic theory fails
- **Given** a scratch org-owned table created with RLS in a scratch schema and absent from the override map
- **When** the coverage test runs
- **Then** the table is picked up automatically and tested, and a scratch table WITHOUT RLS makes the suite fail (the negative control)

### REL-R7-4-AC2: Every table is exercised
- **Given** the migrated schema at the Gate 4 head
- **When** the coverage test runs
- **Then** its output lists the number of tables, the number org-owned, the number platform-listed and the number of cases, every org-owned table has the four cases (read, update or delete, insert, no context), and the counts are stable between runs

### REL-R7-4-AC3: Platform tables are listed, not skipped
- **Given** tables without `org_id` (platform registry, operator realm)
- **When** the test classifies them
- **Then** each is in the written platform list with a reason, and the operator boundary tests (`OperatorBoundaryTests`) still pass

### REL-R7-4-AC4: API layer 404 matrix
- **Given** organization B's user and a sampled id route per module from the endpoint metadata
- **When** B requests A's ids
- **Then** each answers 404 with the identical body as a random missing id (no entity name, no detail difference)

### REL-R7-4-AC5: Run 7 additions are covered
- **Given** `app.report_export_request`, the users import batch and rows, `import_batch.column_map`, the class library add, first-steps and the three new exports
- **When** the suite runs
- **Then** each is covered by the generic theory or an explicit test already in its entry, with a failing negative control, and B sees none of A's counts

### REL-R7-4-AC6: Time and flakiness
- **Given** the generated theory of several hundred cases
- **When** it runs in the full regression
- **Then** it is deterministic (no shared mutable state between cases, clock injected), completes within a stated budget (for example under 5 minutes) and passes three consecutive runs

## Permissions

None. The test uses the database owner connection and the application role as the existing isolation tests do.

## Blast radius

Test code only (plus docs); possible findings are real missing RLS, fixed through a new migration (M077 or later), never by editing M001 to M074. Risk Low; High value.

## Screens

None.

## Out of scope here

Penetration testing, changing RLS design, operator-realm redesign.

## Open questions

- None.

## Test notes

structural plus integration (the integration database fixture); keep the hand statements as overrides; run in the one full regression at Gate 4.

## Resolution (Run 7 Developer)

- Evidence: commit 225a2dd (harness, scale-up, baseline doc), with af16efb..0af6ee4 and d218a13 for the REL tests. R4ComputedIsolationTests (QA qa16): every table of the migrated schema classified (241 org-owned with forced RLS, 20 platform tables listed with reasons, partitions under their parent), 964 generated cases (read, update or delete, insert with the other organization's id, no context), negative control (a copy without RLS leaks and fails the suite), API 404 matrix over 10 sampled routes in 9 modules (identical body to a missing id); three consecutive runs green in about 12 s each. The hand theory is kept beside it.
- Disposition: resolved; full regression at the Gate 4 head owed; the measured stack ran a Debug API (stated in the doc)
