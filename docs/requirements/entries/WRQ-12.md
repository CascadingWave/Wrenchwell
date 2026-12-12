---
id: WRQ-12
title: "Abuse controls on link and QR intake"
module: "Work requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-12; docs/requirements/modules/cmms-business-requirements.md line 38; panel review 01; PR03 3.3, 6.1"
parent: "WRQ-12 (Module A). Tags INF; panel review 1 (raised from Should); DEC D3; SME:PN, WF."
decisions: ["Addendum D3", "BR D3", "R-3", "R-4", "R-7", "R-8"]
owner-overlap: "WRQ-02 same endpoint, WRQ-09 safety bypass, WRQ-07 spam, WOM-38 export neutralization, RequestLimits.cs"
screens: ["scr-wrq-intake-admin", "scr-wrq-public-form", "scr-wrq-public-confirm"]
components: []
---

# WRQ-12 - Abuse controls on link and QR intake

## Requirement

Full source text: "Link or QR submissions have abuse controls: rate limiting, bot protection, no disclosure of internal data, a per-site on/off switch, link rotation and expiry, abuse reporting, and an option to hold submissions from unknown contacts for approval. **Safety-flagged submissions (WRQ-09) bypass the hold for unknown contacts but stay rate-limited; held submissions have a fallback reviewer so a small site is never deadlocked.** Anonymous responses disclose no internal data (see WRQ-02 and WRQ-15). Text from anonymous submissions has spreadsheet formulas neutralized when exported (PR03 6.1)."

Screens: scr-wrq-intake-admin (enable/disable, rotate, expiry, QR, limits, designated and fallback reviewers), scr-wrq-public-form (abuse report action). Permission area: requests (administer). RS: disclosure, tenant isolation, export.

REUSE: `Wrenchwell.Api/Infrastructure/RequestLimits.cs` (global limiter per organization and client; anonymous requests limited per IP by `Web:AnonymousRequestsPerWindow`; named policy pattern), QRCoder, the CSV/export module for formula neutralization (also WOM-38), `Web:TrustedProxies` for per-address limits [V grounding_A section 8]. NET-NEW: a named policy `public-intake` (it must not reuse CredentialsPolicy by accident; the SAML ACS bucket fix (c) is made only if `RequestLimits.cs` is edited, which it is), self-hosted bot controls, `intake_link` with token hash and `abuse_report`. No external CAPTCHA (no-egress structural test).

Decision: link default OFF; enabling is blocked until designated reviewers and a fallback reviewer are set (R-3). Bot controls: per-form signed token (one-time, 30 minutes, also the idempotency key), honeypot field, minimum time to submit, optional self-hosted proof of work (R-7). Rate limits at link, IP and contact level. Link rotation has no grace period by default; an admin may extend per rotation, audited (R-4). Unknown contacts are held by default for the fallback reviewer; safety-flagged skip the hold but stay rate-limited. Old, off or expired links show a neutral notice that names no site or tenant. Exports prefix cells that start with =, +, - or @. Audit: requests.intakelink.created, enabled, disabled, rotated, requests.abuse.reported.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a poster QR survives a rotation only if a grace period is extended; default none, admin may choose, audited [V grounding_B2].
- Walter Fontaine [SME]: a flood of fake safety reports; the per-link and per-contact bypass limit is the only brake, so it is tested [V].
- Per-address limiting depends on `Web:TrustedProxies`; without it hosts share a bucket (Gate 5 (k)) [V grounding_A].
- Whether a proof-of-work challenge is shown by default is [U]; lean off, available.

## Acceptance

### WRQ-12-AC1: Rotated link is dead and silent

- **Given** a link rotated by an administrator
- **When** the old link is opened or posted to
- **Then** the page says the link is no longer active, nothing is stored, and no site or tenant name is revealed; `requests.intakelink.rotated` is audited

### WRQ-12-AC2: Rate limit and hold

- **Given** a client over the intake rate limit, and an unknown contact with hold enabled
- **When** the client posts, and the contact submits
- **Then** the first receives 429 with Retry-After and nothing is stored, and the second request waits in Held for the fallback reviewer

### WRQ-12-AC3: Cannot enable without reviewers (negative)

- **Given** a link with no designated or fallback reviewer
- **When** an administrator turns it on, and a Planner without requests.administer tries
- **Then** enabling is refused with the reason stated, and the Planner gets 403

### WRQ-12-AC4: Formula neutralized on export

- **Given** a description beginning `=cmd|' /C calc'!A0`
- **When** the request list is exported to CSV
- **Then** the cell is neutralized and the export is audited

### WRQ-12-AC5: Phone form with bot controls

- **Given** a 320 px phone submitting in under the minimum time, and a normal submission
- **When** each posts
- **Then** the fast post is refused without data loss in the form, the normal one succeeds, and the honeypot field is not visible or focusable

## Out of scope here

A hosted CAPTCHA (banned by the no-egress rule); real scanner (WRQ-03).

## Open questions

- Rotation grace default none (R-4); proof-of-work default off.

## Test notes

api: limiter policy, token reuse, hold and bypass. structural: public route does not use CredentialsPolicy; no external host. isolation: intake_link. e2e: rotation, @phone.
