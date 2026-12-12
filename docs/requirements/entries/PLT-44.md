---
id: PLT-44
title: "Scripted tenant provisioning from a template"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A19"]
owner-overlap: "Owner."
screens: ["scr-plt-tenant-add", "scr-plt-tenant-detail", "scr-plt-template-list", "scr-plt-template-form"]
components: []
---

# PLT-44 - Scripted tenant provisioning from a template

## Requirement

Verbatim from the Module H table (priority column: Should; source: SME:PN; open question: none):

> **Tenant provisioning** from a template (default configuration, pack switches, first administrator invited), scripted and logged

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: scripted, logged, repeatable; no data copied from other tenants [V spec fn-plt-provisioning, scr-plt-tenant-add].

## Acceptance

### PLT-44-AC1: Provision from template

- **Given** a template and a first administrator email
- **When** the operator provisions
- **Then** the organization is active with the template's defaults and pack switches, an invitation goes to the first administrator and a lifecycle event is logged

### PLT-44-AC2: No cross-tenant copy (negative)

- **Given** existing tenants with data
- **When** a new tenant is provisioned
- **Then** no record from another organization exists in the new one

### PLT-44-AC3: Duplicate name or code

- **Given** a name or short code used anywhere in the installation
- **When** provisioning is attempted
- **Then** refused

### PLT-44-AC4: Template versions

- **Given** a template edited after use
- **When** a tenant provisioned earlier is viewed
- **Then** it keeps the version it came from; a new version is recorded

### PLT-44-AC5: Script repeatability (edge)

- **Given** the provisioning script run twice with the same inputs
- **When** the second run executes
- **Then** it is refused or idempotent with no duplicate organization

## Out of scope here

Self-service signup; billing.

## Open questions

- None.

## Test notes

ops-script: provisioning script run. api: provisioning endpoint. e2e: add tenant.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence ProvisioningTests.PLT44_AC1_GivenTemplateAndFirstAdmin_WhenProvisioned_ThenActiveWithBaselineAndInvitation
- AC2: evidence ProvisioningTests.PLT44_AC2_GivenExistingTenantsWithData_WhenProvisioned_ThenNothingCopied
- AC3: evidence ProvisioningTests.PLT44_AC3_GivenUsedNameOrCode_WhenProvisioning_ThenRefused
- AC4: evidence ProvisioningTests.PLT44_AC4_GivenTemplateEditedAfterUse_WhenTenantViewed_ThenKeepsItsVersion
- AC5: evidence ProvisioningTests.PLT44_AC5_GivenSameInputsTwice_WhenProvisioned_ThenSecondRefusedNoDuplicate
