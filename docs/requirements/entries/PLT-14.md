---
id: PLT-14
title: "Single sign-on (OpenID Connect built, SAML 2.0 deferred)"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH3", "A10"]
owner-overlap: "Owner. PLT-45 holds SSO settings per tenant."
screens: ["scr-idn-user-detail", "scr-idn-signin", "ref-idn-idp-config"]
components: []
---

# PLT-14 - Single sign-on (OpenID Connect built, SAML 2.0 deferred)

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: CMP 4/4 (SSO, mostly higher tiers); Fiix states SAML 2.0 and OIDC [V]; SME:PN; open question: DH3):

> **Single sign-on** with the customer's identity provider: OpenID Connect and SAML 2.0

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: build OIDC in S1 behind IExternalLoginProvider and record SAML as a split rather than leaving it ambiguous [V Consult_Priya_Nair s2]. The amendment defers SAML 2.0 (no licence-clean library verified) [V arch_decisions_brief amendments; TraceabilityMatrix PLT-14].
- Priya: the IdP issuer is a licensee-configured outbound target and is allowed by PLT-04 [V H-platform PLT-04].

## Acceptance

### PLT-14-AC1: OIDC sign-in with a linked identity

- **Given** a configured OIDC provider and a user whose external identity is linked
- **When** they sign in via the company account
- **Then** they are mapped to exactly one user of the organization and a session starts; an unlinked external identity is refused

### PLT-14-AC2: Provider unreachable

- **Given** the provider is down
- **When** a user tries single sign-on
- **Then** the failure is shown and local sign-in is offered where allowed

### PLT-14-AC3: Cross-organization mapping (negative)

- **Given** an external identity linked in organization A
- **When** it is presented to organization B's sign-in
- **Then** it does not map to any B user and is refused

### PLT-14-AC4: Deactivated user

- **Given** a linked user deactivated
- **When** they sign in via OIDC
- **Then** sign-in is refused

### PLT-14-AC5: SAML 2.0 explicitly deferred

- **Given** the build
- **When** the IdP configuration screen is inspected
- **Then** no SAML option is offered; the Not Built list names SAML 2.0 with the reason; this item is tested as OIDC only

### PLT-14-AC6: Provider settings are audited

- **Given** an admin edits the provider issuer and client secret
- **When** the change is saved
- **Then** an audit event exists with the secret redacted and the secret is never shown again

## Out of scope here

SAML 2.0 (deferred to a later run); SCIM provisioning; just-in-time user creation unless specified.

## Open questions

- Is automatic user creation on first OIDC sign-in wanted, or link-only? Spec assumes link-only.

## Test notes

backend: federation mapping unit tests. api: callback handling with a stub IdP. e2e: stub-IdP sign-in.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence SsoTests.PLT14_GivenStubProvider_WhenCallbacksArrive_ThenMappedOrRefusedAndNoUserCreated
- AC2: evidence SsoTests.PLT14_GivenStubProvider_WhenCallbacksArrive_ThenMappedOrRefusedAndNoUserCreated
- AC3: evidence SsoTests.PLT14_GivenStubProvider_WhenCallbacksArrive_ThenMappedOrRefusedAndNoUserCreated
- AC4: evidence SsoTests.PLT14_GivenStubProvider_WhenCallbacksArrive_ThenMappedOrRefusedAndNoUserCreated
- AC5: evidence SsoTests.PLT14_AC5_AC6_GivenProviderEdits_WhenSaved_ThenSecretNeverShownAuditedAndSamlRefused
- AC6: evidence SsoTests.PLT14_AC5_AC6_GivenProviderEdits_WhenSaved_ThenSecretNeverShownAuditedAndSamlRefused
- Review fix round 1 (D88, CR3): identity provider calls never use a proxy (connect-time address check sees the provider) - R6gSecurityFixUnitTests.R6h_CR3_GivenProxyConfigured_WhenOidcHandlerCallsProvider_ThenConnectsDirectlyAndProxyNeverContacted
