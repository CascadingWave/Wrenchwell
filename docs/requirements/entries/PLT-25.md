---
id: PLT-25
title: "Dependency and vulnerability scanning each release"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A18"]
owner-overlap: "Owner (release process)."
screens: ["non-screen function"]
components: []
---

# PLT-25 - Dependency and vulnerability scanning each release

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: Podium 2 onboarding rule; STK; open question: none):

> Dependency and vulnerability scanning each release; supported-version and end-of-life check when the stack is declared at onboarding

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: a dependency can introduce a hidden outbound call (risk 10); the dependency list also feeds the security pack [V Consult_Priya_Nair s6; spec fn-plt-security-docs].

## Acceptance

### PLT-25-AC1: Scan runs for every release

- **Given** a release candidate
- **When** the release process runs
- **Then** a dependency and vulnerability scan of backend and frontend packages is executed and its findings are in the release report

### PLT-25-AC2: Blocking threshold

- **Given** a finding at or above the agreed severity with no recorded exception
- **When** the release gate is evaluated
- **Then** the release is blocked until fixed or an exception is recorded with owner and reason

### PLT-25-AC3: Support status check

- **Given** the declared stack and versions
- **When** the check runs
- **Then** any end-of-life or unsupported version is listed in the report

### PLT-25-AC4: Licence list (edge)

- **Given** the dependency inventory
- **When** it is generated
- **Then** it includes licence identifiers so that commercial redistribution can be checked (supports A13/A16)

## Out of scope here

Runtime scanning; third-party penetration test.

## Open questions

- Severity threshold and exception process are not defined in the BR.

## Test notes

ops-script: scan job and report check in CI. backend: n/a.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence scripts/ops/release-scan.sh on 58d12c4: PASS, report work/release_scan_1.0.0-run1.md (46 .NET projects 0 vulnerable, npm production 0 vulnerabilities); earlier scans recorded in the status file (03:47)
- AC2: evidence scripts/ops/release-scan.sh blocks on a finding without an exception row (owner, reason, expiry) in scripts/ops/vuln-exceptions.txt; exceptions file empty. Note: the blocking path was not exercised with a real finding (none exist)
- AC3: evidence release-scan.sh outdated checks (dotnet list package --outdated, npm outdated --omit=dev: none) in the release report; docs/library-currency.md (support status per declared stack item, e.g. Angular 22 Active to 2027-06, LTS to 2028-06)
- AC4: evidence the release report's package list and docs/licence-register.md (licence identifier for every package)
- Review fix round 1 (D88, CR1): the gate parses continuation-line advisories and fails closed on unparsed severity lines, missing project results and "No assets file" - scripts/ops/tests/release-scan.test.sh cr1_* cases (24/24)
