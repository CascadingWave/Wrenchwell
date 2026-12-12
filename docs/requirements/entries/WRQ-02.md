---
id: WRQ-02
title: "Anonymous request by link or QR with verified contact"
module: "Work requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-02; docs/requirements/modules/cmms-business-requirements.md line 28; PR03 6.1"
parent: "WRQ-02 (Module A). Tags CMP 4/4; SME:MD, RT, WF. Open: is name plus contact enough traceability; minimal fields for anonymous users."
decisions: ["Addendum D3", "Addendum D4", "BR D3", "BR D8", "R-1", "R-2", "R-13"]
owner-overlap: "WRQ-12 abuse controls on the same endpoint, WRQ-03 fields, WRQ-15 what anonymous may see, WRQ-09 safety bypass, WRQ-08 status page"
screens: ["scr-wrq-public-form", "scr-wrq-public-confirm", "scr-wrq-public-status", "scr-wrq-intake-admin"]
components: []
---

# WRQ-02 - Anonymous request by link or QR with verified contact

## Requirement

Full source text: "Anyone with a link or QR code can submit a request without an account by giving a name and a contact method. The contact must be verified (confirmation link) or restricted to email; a phone number alone is not accepted while there is no SMS (D8). Notices sent to an anonymous submitter are rate-limited. Anonymous users see minimal fields only (see WRQ-15)."

Screens: scr-wrq-public-form (own layout, no staff shell), scr-wrq-public-confirm (reference code, check your email), scr-wrq-public-status (reference code plus emailed token), scr-wrq-intake-admin (link, QR). Permission area: requests (administer for the link; the public routes are `.Public()`).

NET-NEW: no public request route, token, anonymous tenant resolution or captcha/honeypot exists [V grounding_A sections 7 and 8]. Tenant is resolved by an unguessable link token in the URL path `{PublicBaseUrl}/r/{token}` (token stored hashed in `intake_link`); no tenant data appears before submit except location labels inside the link scope. REUSE: `.Public()` endpoint marker, the double-submit CSRF cookie (same-origin form), `INotifier` and email outbox, QRCoder (WRQ-12/MOB-03), the Run 2 limiter (named policy added in WRQ-12). Anonymous requests have no principal, so `ClientOperationMiddleware` does not apply; a per-form submission token plays the idempotency role (MOB-08).

Decision (RS, disclosure and tenant isolation): the contact is an email address only; the form refuses a phone number alone. The request is stored Unconfirmed and is invisible to triage until the confirmation link is followed (R-13), except safety-flagged requests (WRQ-09). Status lookup needs the reference code plus the emailed token; an unknown, wrong-tenant or not-yours code returns one generic answer, rate limited (R-1). The reference code is 10 characters from an unambiguous alphabet (for example K7QF-92XT), at least 40 bits, unique per tenant, never sequential. Audit: requests.request.submitted, requests.request.confirmed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: the mail app may open the link in an in-app browser; the confirmation must work in any browser without sign-in and must not lose a typed draft [V grounding_B2].
- Walter Fontaine [SME]: a hazard report from someone who never confirms must still reach a human (WRQ-09, R-1) [V].
- Priya Nair [SME]: a guessed reference code must reveal nothing [V].
- Whether name plus verified email is enough traceability is [U]: source open question.

## Acceptance

### WRQ-02-AC1: Submit, store Unconfirmed, confirm

- **Given** a valid enabled intake link
- **When** an anonymous visitor enters a name, an email and a description and submits, then follows the single-use confirmation link
- **Then** the request is stored Unconfirmed with a reference code and a confirmation email, becomes Submitted on confirmation, and `requests.request.submitted` and `requests.request.confirmed` are audited

### WRQ-02-AC2: Phone number alone refused (negative)

- **Given** the public form
- **When** the visitor gives only a phone number as contact
- **Then** the form refuses with "enter an email address" and stores nothing

### WRQ-02-AC3: Confirmation link used twice

- **Given** a request already confirmed
- **When** the link is opened again
- **Then** the page says it is already confirmed and no second request is created

### WRQ-02-AC4: Lookup discloses nothing

- **Given** a status page request with an unknown code, a code from another organization, and a valid code without its token
- **When** each is submitted
- **Then** all three return the same generic "could not find that" answer after the same delay, and the burst is rate limited

### WRQ-02-AC5: Phone, mini-browser and anonymous notice limits

- **Given** a 320 px phone opening the link from a camera app that drops cookies, and a submitter with repeated status changes
- **When** the form is submitted and notices are sent
- **Then** the form works with no cookie or stored state, and anonymous notices collapse into one digest within the rate limit

## Out of scope here

Abuse controls and rotation (WRQ-12); attachments scan (WRQ-03); duplicate counts (WRQ-15).

## Open questions

- Minimal fields for anonymous users and traceability sufficiency: to be set with a practitioner (source); conservative lean applied.

## Test notes

api: public route tests incl. generic answers and timing. isolation: intake_link and request tables with negative controls. e2e: submit and confirm, @phone. Structural: public route has no third-party script.
