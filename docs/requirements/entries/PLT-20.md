---
id: PLT-20
title: "Service accounts and API keys"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A10", "A21"]
owner-overlap: "Owner. PLT-34 readings use these keys."
screens: ["scr-idn-svcacct-list", "scr-idn-svcacct-form"]
components: []
---

# PLT-20 - Service accounts and API keys

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: SME:PN; open question: none):

> **Service accounts and API keys** with scoped permissions, expiry and revocation

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: key shown once and stored hashed; header only, never query string (PLT-21); expiry with no grace; revocation propagates within a stated cache TTL; key stops when owner is deactivated [V Consult_Priya_Nair 'Given/When/Then additions' PLT-20].
- Walter Fontaine: every call is an audit event with actor kind service [V spec fn-idn-api-authentication].

## Acceptance

### PLT-20-AC1: Scoped key

- **Given** a key scoped to read assets
- **When** it calls a write endpoint
- **Then** 403 and a permission-denied event

### PLT-20-AC2: Expiry

- **Given** a key past its expiry
- **When** it is used
- **Then** 401 with no grace period

### PLT-20-AC3: Revocation

- **Given** a key revoked while calls are in flight
- **When** the next call arrives
- **Then** it fails; the maximum propagation delay equals the documented cache TTL and the test asserts it

### PLT-20-AC4: Shown once

- **Given** a newly created key
- **When** the page is reloaded or the key fetched through the API
- **Then** the secret is not retrievable and the database holds only a hash

### PLT-20-AC5: Header only

- **Given** a key placed in a query string
- **When** the request is sent
- **Then** it is rejected and the value is not written to logs

### PLT-20-AC6: Owner deactivated

- **Given** the key owner is deactivated
- **When** the key is used
- **Then** it stops working

### PLT-20-AC7: Organization scope (negative)

- **Given** a key of organization A
- **When** it is given an id of organization B
- **Then** 404

### PLT-20-AC8: Audit of key events

- **Given** creation, use, revocation
- **When** events occur
- **Then** each is an audit event; key events are a retention-governed record type

## Out of scope here

OAuth client credentials flow; webhooks (S5).

## Open questions

- Maximum key lifetime allowed.

## Test notes

backend: hashing and scope tests. api: all scenarios. e2e: key creation display.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence ServiceAccountTests.PLT20_AC1_GivenReadAssetsKey_WhenWriteEndpointCalled_Then403AndDeniedEvent
- AC2: evidence ServiceAccountTests.PLT20_AC2_GivenExpiredKey_WhenUsed_Then401WithoutGrace
- AC3: evidence ServiceAccountTests.PLT20_AC3_GivenKeyRevokedWhileInUse_WhenNextCallArrives_ThenFailsWithinDocumentedTtl
- AC4: evidence ServiceAccountTests.PLT20_AC4_GivenNewKey_WhenReloadedOrFetched_ThenSecretNotRetrievableAndOnlyHashStored
- AC5: evidence ServiceAccountTests.PLT20_AC5_GivenKeyInQueryString_WhenSent_ThenRejectedAndNotLogged
- AC6: evidence ServiceAccountTests.PLT20_AC6_GivenOwnerDeactivated_WhenKeyUsed_ThenStops
- AC7: evidence ServiceAccountTests.PLT20_AC7_GivenKeyOfOrgA_WhenGivenIdsOfOrgB_Then404
- AC8: evidence ServiceAccountTests.PLT20_AC3_GivenKeyRevokedWhileInUse_WhenNextCallArrives_ThenFailsWithinDocumentedTtl; ServiceAccountTests.PLT20_AC4_GivenNewKey_WhenReloadedOrFetched_ThenSecretNotRetrievableAndOnlyHashStored
