---
id: PLT-38
title: "Branding on printed output"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH9", "A16"]
owner-overlap: "Owner. AST-24 consumes it for labels."
screens: ["scr-plt-orgsettings-detail", "ref-ast-label-formats"]
components: []
---

# PLT-38 - Branding on printed output

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: CMP 1/4 (Fiix branding; Limble white label at Enterprise); open question: DH9):

> **Branding**: licensee logo and name on printed work orders, labels and reports; full white-label is a Could

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux: the licensee name on the label is useful; a missing logo must not break printing [V Consult_Rosalie s2; spec fn-plt-branding-render].

## Acceptance

### PLT-38-AC1: Name and logo appear

- **Given** an organization with a licensee name and logo saved
- **When** a label and a printed output are rendered
- **Then** both show the name and logo

### PLT-38-AC2: Missing logo falls back

- **Given** no logo
- **When** a label is rendered
- **Then** the name alone is shown and no error occurs

### PLT-38-AC3: Bad logo upload (negative)

- **Given** a file that is not an image or exceeds the size limit
- **When** it is uploaded
- **Then** it is refused by content-type allow-list and size limit

### PLT-38-AC4: Isolation

- **Given** organizations A and B with different logos
- **When** A prints a label
- **Then** A's branding only; B's logo is never reachable by A

## Out of scope here

Full white-label (Could); custom domain.

## Open questions

- None.

## Test notes

backend: render fallback. api: upload validation. e2e: print preview.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence LabelAndBadgeRulesTests.PLT38_GivenBranding_ThenNameAlwaysLogoWhenPresentAndTextEncoded; LabelPrintTests.PLT38_GivenAssetRecordExport_WhenReadableViewProduced_ThenBrandingShown; LabelPrintTests.PLT38_GivenOrgBranding_WhenLabelsPrinted_ThenOwnNameAndLogoOnly
- AC2: evidence LabelAndBadgeRulesTests.PLT38_GivenBranding_ThenNameAlwaysLogoWhenPresentAndTextEncoded; LabelPrintTests.PLT38_GivenAssetRecordExport_WhenReadableViewProduced_ThenBrandingShown; LabelPrintTests.PLT38_GivenOrgBranding_WhenLabelsPrinted_ThenOwnNameAndLogoOnly
- AC3: evidence SettingsTests.PLT38_GivenLogoUploads_WhenRenderingAndValidating_ThenAllowListSizeFallbackAndIsolation
- AC4: evidence LabelPrintTests.PLT38_GivenOrgBranding_WhenLabelsPrinted_ThenOwnNameAndLogoOnly; SettingsTests.PLT38_GivenLogoUploads_WhenRenderingAndValidating_ThenAllowListSizeFallbackAndIsolation
