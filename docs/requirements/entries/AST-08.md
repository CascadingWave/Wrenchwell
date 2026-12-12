---
id: AST-08
title: "CSV import with template, dry run, validation, duplicates, error report"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A5", "A17", "A21"]
owner-overlap: "PLT-31 owns the import framework; AST-08 supplies templates (panel review 1 section 3)"
screens: ["scr-ast-import-list", "scr-ast-import-wizard", "scr-ast-import-detail", "scr-ast-dq-list", "ref-plt-numbering"]
components: []
---

# AST-08 - CSV import with template, dry run, validation, duplicates, error report

## Requirement

**CSV import** with a template, dry run, validation, duplicate detection and an error report; import of locations, assets, hierarchy and classes

Priority and source tags in the BR file: Must; CMP 4/4 stated; RES 6, 8. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: dry run runs the same code as commit in a rolled-back transaction; all-or-nothing default with optional skip-bad-rows; external_key is idempotent; undo only if unused (Consult_Anil_Raman s6) [V]

## Acceptance

**Scenario 1: Dry run writes nothing**
- Given a CSV of 100 assets with 3 bad rows
- When the user runs a dry run
- Then zero rows are written and the report lists the 3 row numbers with reasons

**Scenario 2: Default mode is all-or-nothing (negative)**
- Given the same file
- When the user commits in the default mode
- Then nothing is imported and the 3 bad rows are listed

**Scenario 3: Skip-bad-rows mode**
- Given the same file
- When the user chooses skip bad rows and commits
- Then 97 rows import, the error file holds the 3 rows as the same CSV plus an error column, and one batch audit event is written

**Scenario 4: Same file twice (edge)**
- Given a committed batch
- When the same file is uploaded again
- Then a duplicate-file warning shows and the second commit creates 0 rows and reports 100 unchanged

**Scenario 5: Parent cycle in the file (negative)**
- Given rows where A's parent is B and B's parent is A
- When a dry run executes
- Then those rows are errors and the others follow the chosen mode

**Scenario 6: Undo only when unused (edge)**
- Given a committed batch with one created asset later edited
- When the user chooses Undo batch
- Then undo is refused with the reason and the user is told to retire instead

**Scenario 7: Another organization gets 404**
- Given An import batch exists in organization A and a user signed in to organization B
- When the user requests /imports/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Column mapping (PLT-54, outside S1)
- Readings CSV details (PLT-34)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Row and size limits are not fixed in the files read; set at build time and record them

## Test notes

backend: staging, dry run equals commit. api: batch endpoints, 404 across organizations. e2e: wizard with the error-file round trip.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence ImportTests.AST08_S1_GivenHundredAssetsWithThreeBadRows_WhenDryRun_ThenNothingWrittenAndBadRowsListed
- S2: evidence ImportTests.AST08_S2_GivenThreeBadRows_WhenCommitInDefaultMode_ThenNothingImportedAndBatchRejected
- S3: evidence ImportTests.AST08_S3_GivenSkipBadRows_WhenCommit_Then97ImportedAndErrorFileHoldsThreeRows; ImportTests.AST08_S3_GivenErrorFileFixed_WhenUploadedAgain_ThenRemainingRowsImport
- S4: evidence ImportTests.AST08_S4_GivenCommittedBatch_WhenSameFileUploadedAgain_ThenDuplicateWarningAndAllUnchanged
- S5: evidence ImportFrameworkTests.AST08_S5_GivenParentLinks_WhenPlanned_ThenCyclesFlaggedAndParentsFirst
- S6: evidence ImportTests.AST08_S6_GivenCommittedBatch_WhenUndo_ThenRefusedIfUsedElseRetiredAndAudited; ImportTests.AST08_S6_GivenPlanner_WhenUndo_Then403
- S7: evidence ImportIsolationTests.AST08_S7_GivenOrgBBatch_WhenOrgAReadsOrWritesById_Then404IdenticalAndNothingWritten
- Review fix round 1 (D88, CR4): the error-file transform is reversible for values that start with an apostrophe - R6hImportTests.R6h_CR4_GivenErrorFileWithApostropheValues_WhenFixedAndUploadedAgain_ThenStoredValuesEqualOriginals; unit R6h_CR4_*
