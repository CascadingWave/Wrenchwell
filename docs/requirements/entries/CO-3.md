---
id: CO-3
title: "Carry-over CSE-12 and OBS-1: signer role set by the server, execute right checked at the order's site"
module: "Work orders (WOM) - step signatures"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_C.md section 1b rows CSE-12 and OBS-1; Runs/Run3/Gate5_Report_Run3.md section 2.1; Addendum Run 4 D26"
parent: "CSE-12 and OBS-1 (Run 3 Gate 4 review, same file). Round R1."
decisions: ["Addendum D26", "Run 3 D1-D5 signature rulings"]
owner-overlap: "PM-generated checklists reuse step signing; PMS-16 finding capture at completion; Run 3 WOM signature rules"
screens: ["scr-wom-detail"]
components: []
---

# CO-3 - Signer role chosen by the server (CSE-12) and execute right at the order's site (OBS-1)

## Requirement

Two findings in one file, fixed together. CSE-12: the client chooses the signer role on a step signature (SignatureService lines 74 and 75). OBS-1: step signing checks the sign right at the site but not the execute right at the order's site (EnsureHolderAsync, near line 225). PM-generated checklists reuse step signing, so both become reachable for every routine order. Tier 1 behaviour change, listed for Scott [V grounding_C section 1b].

REUSE (confirmed path): `backend/src/Wrenchwell.Modules.Work/SignatureService.cs`; permissions `work_orders.sign` and `work_orders.execute` and `WorkAccess.HasForSiteAsync` in `backend/src/Wrenchwell.Modules.Work/WorkAccess.cs`; the signature rulings of Run 3 (simple level on a personal device, shared device needs fresh password or personal PIN, throttle, PIN pause) stay exactly as they are [V grounding_C section 3]. NET-NEW: the server-derived signer role (taken from the holder's effective roles and the step's required role, never from the request body), an execute-at-order-site check in the holder verification, the error codes.

Decision: the request carries no signer role field that the server trusts; the role is derived and stored with the signature; a signer needs work_orders.sign at the order's site and work_orders.execute at the order's site; a PIN signer is a badge holder with the custom role that carries both. Existing signatures are not rewritten.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a signature that records a role the signer does not hold is worthless as a record [INF].
- Rosalie Thibodeaux [SME]: a technician on a shared device must not see new friction on valid signing; only invalid combinations are refused [INF].
- Whether a signer holding two eligible roles chooses which one applies is [U]; lean: the server picks the step's required role if held, else refuses.
- Roles/audit: RS. Refused attempts are audited without secrets; credentials never logged.

## Acceptance

### CO-3-AC1: Signer role comes from the server

- **Given** a Technician holding work_orders.sign and work_orders.execute at Site A and a step requiring the technician role
- **When** they sign the step and the request body also carries a different role value
- **Then** the stored signature records the role the server derived, the client value is ignored, and the existing step-signature audit event carries the derived role

### CO-3-AC2: Forged role refused (negative)

- **Given** a user who holds no role satisfying a supervisor-level step
- **When** they send a signature claiming the supervisor role
- **Then** the signature is refused with a stable error code, nothing is stored, and the refusal is audited without the credential

### CO-3-AC3: Execute right at the order's site is required

- **Given** a user with work_orders.sign at Site A and work_orders.execute only at Site B, and an order at Site A
- **When** they sign a step on the order
- **Then** the signature is refused, and when execute is granted at Site A the same request is accepted

### CO-3-AC4: Out-of-site and cross-tenant answers (negative)

- **Given** an order at a site outside the signer's sites and an order of organization B
- **When** the user requests to sign a step on either
- **Then** the answer is 404 with no hint and no signature row exists

### CO-3-AC5: Valid signing paths unchanged

- **Given** a badge holder with the PIN custom role on a shared device
- **When** they sign with a fresh personal PIN
- **Then** the signature is accepted, the throttle and pause rules apply as before, and no new prompt appears

## Out of scope here

Signature notice dedupe (RC-1), PIN pause UI polish (RF-C to RF-H), Part-11-style signing (default OFF).

## Open questions

- Behaviour when a signer holds two roles that both satisfy the step (lean: step's required role).

## Test notes

integration: forged role body, site-split permissions, 404 cases; regression named for both findings. No e2e change.

## Resolution (Run 4)

- Evidence: Run 4 round R1b on branch feature/20261104-wrenchwell-run4. Step signature role set by the server (completer); a claimed role the signer cannot hold is refused 403 signature_role_not_held and audited without credentials; signing needs work_orders.execute at the order's site (OBS-1). Tests: Integration Run4/CarryOverR1Tests (CO3_AC1..AC5, incl. the badge PIN sibling path).
- Disposition: resolved, verified by automated tests; not yet live-verified in a walk (Gate 5).
