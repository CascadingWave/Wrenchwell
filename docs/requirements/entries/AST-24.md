---
id: AST-24
title: "QR and barcode labels; scan opens the asset"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A12", "A13", "A16"]
owner-overlap: "AST-24 owns labels; PLT-38 owns branding"
screens: ["ref-plt-numbering", "scr-ast-asset-detail", "scr-ast-label-print", "scr-ast-scan", "ref-ast-label-formats"]
components: []
---

# AST-24 - QR and barcode labels; scan opens the asset

## Requirement

Generate and print **QR and barcode labels** (sheet and label printer formats); scanning opens the asset on the phone, offline

Priority and source tags in the BR file: Must; CMP 3/4; SME:RT. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: encode a short stable code or URL, not the tag; QR error correction M or Q; human-readable code avoiding O/0/I/1/L; camera needs HTTPS. Her browser and library facts are [U] and must be verified before relying (Consult_Rosalie_Thibodeaux s1, s2) [V as persona text]

## Acceptance

**Scenario 1: Print sheet labels**
- Given a set of assets
- When an administrator prints in sheet format
- Then each label shows QR, human-readable code, tag, name, location and licensee name, and a label print record and an audit event exist per asset

**Scenario 2: Print in label-printer format**
- Given the label-printer size
- When an administrator previews then prints
- Then print-ready pages at the exact size are produced; PDF is deferred (A16)

**Scenario 3: Scan opens the asset**
- Given a printed QR whose tag was later changed
- When a user scans it in a supported phone browser
- Then the asset opens showing the current tag, with 'reprint recommended'

**Scenario 4: Typed code fallback (edge)**
- Given the camera is denied or the page is not served over HTTPS
- When the user opens Scan
- Then the screen explains why and the typed-code field opens the same asset

**Scenario 5: Code from another organization (negative)**
- Given a label of organization B
- When an organization A user scans it
- Then 'not found in your organization' is shown with no disclosure of B (404)

**Scenario 6: Scan before sign-in**
- Given a scan link opened while signed out
- When the user signs in
- Then the user returns to the asset

**Scenario 7: Offline scan result is deferred**
- Given the S1 build is online-only
- When a user scans with no connection
- Then S1 shows no-signal guidance; opening the result offline is 1b (A12) and not part of S1 acceptance

## Out of scope here

- Offline scan result (1b)
- PDF generation
- Label-printer driver integration
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Which label printers do the first customers own? Is TLS guaranteed at licensee installs? (Rosalie open questions)
- Who owns the real-device scan matrix? A manual gate is recorded in the run

## Test notes

backend: code generation. api: resolve code with tenant check. e2e: typed code. manual: real-device scan matrix.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence LabelAndBadgeRulesTests.AST24_S2_GivenFormats_ThenLabelSizeAndPositionMatchTheStock; LabelPrintTests.AST24_GivenLocationSubtree_WhenListingCandidates_ThenLiveAssetsBelowAreOffered; LabelPrintTests.AST24_S1_GivenAssets_WhenAdministratorPrintsSheet_ThenLabelContentRecordsAndAuditPerAsset
- S2: evidence LabelAndBadgeRulesTests.AST24_S2_GivenFormats_ThenLabelSizeAndPositionMatchTheStock; LabelAndBadgeRulesTests.AST24_S2_GivenLabelPrinter_ThenZplWithCopiesAndNoInjectedCommands; LabelPrintTests.AST24_S2_GivenLabelPrinterFormat_WhenPrinting_ThenExactSizePagesOrZpl
- S3: evidence LabelAndBadgeRulesTests.AST24_GivenScannedText_ThenCodeExtracted; LabelPrintTests.AST24_S3_GivenPrintedLabelThenTagChanged_WhenScanned_ThenCurrentTagAndReprintRecommended
- S4: evidence LabelAndBadgeRulesTests.AST24_GivenScannedText_ThenCodeExtracted; labels.spec.ts: 'scr-ast-scan (AST-04 S5/S6, AST-24 S4/S6) (describe block)'
- S5: evidence LabelPrintTests.AST04_S6_GivenOrgBLabel_WhenOrgAScansOrTypes_Then404WithNoDisclosure
- S6: evidence labels-r5.spec.ts: 'AST-24 S6: a label link opened signed out returns to the asset after sign-in'; labels.spec.ts: 'scr-ast-scan (AST-04 S5/S6, AST-24 S4/S6) (describe block)'
- S7: deviation (D77) - deferred by the scenario's own text: opening a scan result offline is 1b (A12), not part of S1 acceptance; follow-on: 1b offline; decision D77
- Note: Physical-device scan matrix (iOS Safari, Android Chrome, Samsung Internet, Firefox Android), torch, and printed-sheet and ZPL checks on a real printer are a manual gate owed outside the run (docs/scanning-verification.md, D73).
