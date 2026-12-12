---
id: CO-C
title: "Carry-over: SAML ACS shares the credentials limiter bucket (conditional)"
module: "Platform (PLT) - Request limits"
priority: Could
phase: run3
slice: S2
status: Closed
resolution: "Built in R2a commit def71ab (own saml-acs limiter policy, tests) plus R7b AC2 (a throttled ACS redirects to sign-in with sso=throttled; R7bCarryOverTests) in the R7 code commit; resolved, not yet live-verified by the orchestrator"
source: "grounding_C lead (c) R1-7; Architecture Addendum Run 3 D20, D3"
parent: "Run 2 C-14 and C-01"
decisions: ["D20", "D3"]
owner-overlap: "RequestLimits owns the limiter policies; WRQ-02 and WRQ-12 add the public-intake policy in the same file"
screens: []
components: []
---

# CO-C - SAML ACS shares the credentials limiter bucket (conditional)

## Requirement

Condition: fix only if `backend/src/Wrenchwell.Api/Infrastructure/RequestLimits.cs` is edited to add the `public-intake` policy (Addendum D3). If that file is not edited, this item stays carried. In the worktree `IsCredentialRoute` (lines 61-72) lists `/api/v1/auth/sso/saml/acs` at line 66, so the SAML Assertion Consumer Service shares the `credentials` policy and its per-address bucket (line 41-47) with password sign-in. A burst of corporate sign-ins from one address (one office behind one NAT) is then throttled, and the browser, which arrives by form POST from the IdP, gets a raw 429 page instead of a redirect to the sign-in page with a message. Fix: give the ACS its own named policy (same pattern, one extra bucket, its own configuration keys) and make a throttled ACS answer redirect to the sign-in page with the retry-time message. Do not change the global limits (R7 values are still unconfirmed). The new public-intake policy must be a separate policy and must not reuse the credentials policy by accident. Per-address limiting depends on forwarded-header and trusted-proxy handling (grounding_C item (k) 09): document it, do not rely on it behind a proxy without TrustedProxies.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: separating the bucket must not weaken the throttling of the ACS; it is still limited, just not against password guessing from the same address [INF].
- [V] The ACS line and credentials policy exist in the worktree at the cited lines.
- A real SAML IdP round trip is human-owed; tests post a locally signed assertion [V grounding_C owed checks].
- Packaged-proxy per-address counting (C-14) is unverified on a real deployment [V grounding_C].

## Acceptance

### CO-C-AC1: ACS has its own bucket

- **Given** the credentials limit is exhausted for an address by password sign-in attempts
- **When** a valid SAML ACS post arrives from the same address
- **Then** it is not throttled by the credentials bucket

### CO-C-AC2: Throttled ACS redirects

- **Given** the ACS bucket itself is exhausted
- **When** another ACS post arrives
- **Then** the browser is redirected to the sign-in page with the "try again at" message, not a raw 429 page, and the response does not reveal which limit was hit

### CO-C-AC3: Intake policy separate (negative)

- **Given** the public-intake policy added in the same change
- **When** the route-to-policy enumeration test runs
- **Then** intake routes carry only the public-intake policy and credential routes carry only credentials or ACS policies, with no overlap, and global organization and client limits are unchanged

### CO-C-AC4: Condition recorded

- **Given** the end of Run 3
- **When** the Developer closes this entry
- **Then** the closure states either "RequestLimits.cs edited, ACS fixed" or "RequestLimits.cs not edited, carried"

## Out of scope here

Changing global limit values (R7), proxy trust configuration, SAML behaviour itself.

## Open questions

- Default values for the ACS bucket: lean equal to the credentials values; tenant-changeable like the others.

## Test notes

integration: bucket separation and the enumeration test. api: redirect on throttled ACS. No live IdP.
