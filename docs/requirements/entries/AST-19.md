---
id: AST-19
title: "Documents with revision history"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A12", "A17", "DR1"]
owner-overlap: "AST-19 owns documents; INV-04 consumes them (panel review 1 section 3)"
screens: ["scr-ast-asset-detail"]
components: []
---

# AST-19 - Documents with revision history

## Requirement

Documents on the asset (manuals, drawings, photos, procedures) with revision history; viewable offline

Priority and source tags in the BR file: Must; CMP 2/4 stated (Fiix profile, MaintainX attachments); SME:GH, WF. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Walter Fontaine [SME]: every revision stays readable and a correction is a new revision (Assets spec asset detail) [V spec]
- Rosalie Thibodeaux [SME]: photo upload target of three taps, uploaded in the background with a visible pending state (Consult_Rosalie_Thibodeaux s5) [V]

## Acceptance

**Scenario 1: Add a document**
- Given an asset
- When a user uploads a PDF manual
- Then the document is stored with file hash, size, uploader and time, and an audit event is written

**Scenario 2: Revision history**
- Given a document
- When a user adds a new revision
- Then both revisions remain readable and the new one is current; a correction is never an overwrite

**Scenario 3: File type and size limits (negative)**
- Given the allow-list and size limit
- When a user uploads an executable or an oversized file
- Then the upload is refused with the reason and nothing is stored

**Scenario 4: Offline viewing is deferred (edge)**
- Given the S1 build is online-only
- When a user with no connection opens a document
- Then the app says it is offline; offline viewing is a 1b item (A12) and is not part of S1 acceptance

**Scenario 5: Another organization gets 404**
- Given a document of organization A
- When organization B requests its file URL
- Then 404 not found and no file bytes are returned

**Scenario 6: Retained documents cannot be deleted**
- Given a document inside its retention period
- When a user looks for a delete action
- Then none exists

## Out of scope here

- Viewable offline (1b; partial deferral recorded)
- Safety data sheets (INV-04)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- The antivirus hook interface exists but no scanner is bundled (A17); confirm licensee expectation

## Test notes

backend: IFileStore and revisions. api: upload and download with the tenant check. e2e: add and revise a document.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence DocumentTests.AST19_S1_GivenAsset_WhenUserUploadsPdfManual_ThenStoredWithHashSizeUploaderTimeAndAudited
- S2: evidence DocumentTests.AST19_S2_GivenDocument_WhenNewRevisionAdded_ThenBothReadableAndNewOneCurrent
- S3: evidence AssetRecordRulesTests.AST19_S3_GivenBinaryUnderTextType_WhenChecked_ThenRefused; DocumentTests.AST19_S3_GivenAllowList_WhenMaliciousFileUploaded_ThenRefusedWithReasonAndNothingStored; DocumentTests.AST19_S3_GivenSizeLimit_WhenOversizedOrEmptyFileUploaded_ThenRefusedAndNothingStored
- S4: deviation (D77) - deferred by the scenario's own text: offline viewing is a 1b item (A12), not part of S1 acceptance; follow-on: 1b offline; decision D77
- S5: evidence AssetRecordIsolationTests.PLT09_AC1_GivenOrgBAssetRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten; DocumentTests.AST19_S5_GivenOrgADocument_WhenOrgBRequestsFileUrl_Then404AndNoBytes
- S6: evidence DocumentTests.AST19_S6_GivenDocumentInRetention_WhenLookingForDelete_ThenNoneExistsAndArchiveKeepsItReadable

## Run 9 amendment (AM-08)

AM-08 (Run 9 round R5, Addendum D16, 2026-11-14): appended after the original text: "Revision rules (PEN-35): revisions are immutable once approved; each has an approver, an effective date and a superseded state; one document can link to many assets and locations; a work order or procedure reference pins a revision and a later revision does not rewrite the pinned one." Built by PEN-35 (revision state and approver, the freeze trigger tg_document_revision_frozen, app.document_link, app.document_pin) and PEN-36 (the controlled register). The earlier text above stays; this entry stays Closed. Recorded in docs/requirements/run9-amendment-log.md.
