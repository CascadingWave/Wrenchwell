---
id: PLT-40
title: "Data dictionary and schema documentation"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A2"]
owner-overlap: "Owner (documentation)."
screens: ["non-screen function"]
components: []
---

# PLT-40 - Data dictionary and schema documentation

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: CMP 1/4 (Fiix); SME:PN; open question: none):

> A **data dictionary** and database schema documentation

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: generated from the model so it cannot drift; shipped with the product [V spec fn-plt-data-dictionary; SME].

## Acceptance

### PLT-40-AC1: Generated with the build

- **Given** a release build
- **When** the documentation step runs
- **Then** a data dictionary and schema document are produced from the model and shipped

### PLT-40-AC2: Matches the database (drift check)

- **Given** the migrated database and the dictionary
- **When** a script compares tables and columns
- **Then** every tenant table and column in the database appears in the dictionary and vice versa; the build fails on a difference

### PLT-40-AC3: Describes the export schema (edge)

- **Given** the complete tenant export
- **When** its documented schema is compared to the dictionary
- **Then** field names and types agree

## Out of scope here

Business glossary; user manuals.

## Open questions

- None.

## Test notes

ops-script: doc generation and drift check.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence tools/schema-doc/gen.mjs generates docs/data-dictionary/ from the database model (115 tables, 1,695 columns, 3 views), shipped under docs/ in the release package; `--check-only` passes on 58d12c4
- AC2: evidence `node tools/schema-doc/gen.mjs --drift` against the migrated run database: 0 differences (EF history table excluded); the script exits 1 on any difference
- AC3: evidence ExportCompletenessTests.PLT41_PLT40_AC3_GivenCompleteExport_WhenRead_ThenEveryOrganizationTableAndItsColumnsAreDescribed (schema.json columns, types, nullability, D85)
