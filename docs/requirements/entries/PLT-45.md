---
id: PLT-45
title: "Per-tenant configuration"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A14", "A10", "DH9"]
owner-overlap: "Owner. PLT-28 mail, PLT-14 SSO, PLT-38 branding, PLT-12 packs, PLT-23 retention defaults."
screens: ["scr-plt-orgsettings-detail", "scr-plt-configchange-list", "ref-plt-pack-switches", "ref-idn-idp-config", "ref-ntf-templates"]
components: []
---

# PLT-45 - Per-tenant configuration

## Requirement

Verbatim from the Module H table (priority column: Must (1a); custom domain Could; source: CMP 1/4 (Limble white label); SME:PN; open question: none):

> **Per-tenant configuration**: branding, SSO settings, mail settings, notification templates, pack switches, retention defaults; custom domain or subdomain as a later item

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: per-tenant mail and SSO settings with secrets encrypted and never re-displayed [V Consult_Priya_Nair s5; spec scr-plt-orgsettings-detail].
- Custom domain or subdomain is a later Could item [V H-platform PLT-45].

## Acceptance

### PLT-45-AC1: Settings are per organization

- **Given** organizations A and B with different branding, mail, SSO, templates, pack switches and retention defaults
- **When** each is read back
- **Then** each shows its own values and a change in A never alters B

### PLT-45-AC2: Change is logged

- **Given** an admin changes a setting
- **When** it is saved
- **Then** a configuration change entry and an audit event exist; secrets are redacted

### PLT-45-AC3: Permission

- **Given** a non-administrator
- **When** they call the settings endpoint
- **Then** 403

### PLT-45-AC4: Other organization (negative)

- **Given** B's settings id
- **When** A's admin requests it
- **Then** 404

### PLT-45-AC5: Custom domain not offered

- **Given** the settings screen
- **When** it is inspected
- **Then** no custom domain field is present in S1

## Out of scope here

Custom domain or subdomain (Could).

## Open questions

- None.

## Test notes

api: settings. e2e: settings screen. backend: isolation tests.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence SettingsTests.PLT45_AC1_AC4_GivenTwoOrganizations_WhenOneChanges_ThenTheOtherIsUnchanged
- AC2: evidence SessionAndIpAllowTests.PLT19_AC2_GivenIdleTimeoutChanged_WhenNewSessionStarts_ThenNewValueApplies; SettingsTests.PLT45_AC2_GivenIdleTimeoutChange_WhenSaved_ThenChangeLogEntryAndAuditEvent; SsoTests.PLT14_AC5_AC6_GivenProviderEdits_WhenSaved_ThenSecretNeverShownAuditedAndSamlRefused
- AC3: evidence SettingsTests.PLT45_AC3_GivenNonAdministrator_WhenCallingSettings_Then403
- AC4: evidence SettingsTests.PLT45_AC1_AC4_GivenTwoOrganizations_WhenOneChanges_ThenTheOtherIsUnchanged
- AC5: evidence SettingsTests.PLT45_AC5_GivenSettings_WhenInspectedAndInvalidPolicy_ThenNoDomainAndRefused
