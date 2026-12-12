---
id: PLT-07
title: "Security documentation pack"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A18", "A10"]
owner-overlap: "Owner. Feeds PLT-51 security summary."
screens: ["non-screen function"]
components: []
---

# PLT-07 - Security documentation pack

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: CMP stated (vendor SOC 2 claims, not applicable to installed software); SME:PN; open question: none):

> A **security documentation pack**: data flows, ports, encryption, dependency list, supported environments

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: data flows, ports, encryption, dependency list, supported environments; vendor SOC 2 claims are not applicable to installed software [V H-platform PLT-07 source column].

## Acceptance

### PLT-07-AC1: Pack content matches the architecture

- **Given** the shipped security documentation pack and the Technical Architecture
- **When** a reviewer compares ports, data flows, encryption statements and dependency list
- **Then** every port in the compose files appears in the pack, every outbound flow is one the licensee configures, and the dependency list equals the scanned dependency report of the same build

### PLT-07-AC2: Pack is shipped with the product

- **Given** a release build
- **When** the release checklist runs
- **Then** the pack is present in the release artifacts with the build's version and date; the build fails if missing

### PLT-07-AC3: No unverified claims (edge)

- **Given** the pack text
- **When** it is checked for certification or compliance claims
- **Then** none are made (no SOC 2, no regulatory sign-off statement)

## Out of scope here

Customer questionnaire responses; third-party penetration test report.

## Open questions

- Format of the pack (document set versus single PDF) is not specified; print-ready HTML assumed until PDF is licensed (A16).

## Test notes

ops-script: release-artifact check and doc/port consistency script. backend: dependency list generated from the build.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence docs/security/overview.md port table lists the published compose ports 443 and 80 (deploy/compose.yaml) and every internal port; docs/security/egress.md lists only licensee-configured outbound flows (SMTP, OIDC issuer); the dependency list is the release scan report of the same build (docs/security/README.md, work/release_scan_1.0.0-run1.md)
- AC2: evidence docs/install/README.md (the release package contains deploy/, scripts/ops/ and docs/, which includes docs/security/); docs/security/README.md carries the version and date line stamped by the release checklist. Note: the stamp and the fail-if-missing check are release checklist steps, not automated in Run 1
- AC3: evidence docs/security/README.md states "no certification claim and no regulatory sign-off statement"; no SOC 2 or compliance claim in docs/security/ (the "certificate" mentions are TLS certificates)
