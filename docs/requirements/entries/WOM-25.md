---
id: WOM-25
title: "Signatures on a work order or checklist step"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 82; PR03 3.10; decision D12; Run 3 Architecture Addendum D9"
parent: "WOM-25 (Module A). Depends on WOM-51, WOM-28, WOM-29, WOM-13, WOM-30."
decisions: ["D9", "D12", "D10"]
owner-overlap: "WOM-25 owns capture and storage; WOM-51 owns the two levels and the re-authentication rule; WOM-28 and WOM-29 consume signatures"
screens: ["scr-sig-dialog", "scr-wom-execute", "scr-wom-closeout"]
components: []
---

# WOM-25 - Signatures on a work order or checklist step

## Requirement

Full source row text (Module A line 82): "Signatures are captured at the work order or a checklist step, stored with signer identity and time. Signature level follows the closeout level (map in A9). **On a shared device the signer re-authenticates for each signature (fresh credential or PIN per role policy), and a shared-device session ends after an admin-set idle time.**"

Screens: scr-sig-dialog (shared signature dialog, both levels), used from scr-wom-execute (signature step) and scr-wom-closeout. Permission area: `work_orders` with the existing sensitive action `sign` (Actions.Sign).

REUSE: the permission action `sign`, shared-device sessions (PLT-13, 14, 19) and the authentication service for fresh credentials or PIN; `IAuditWriter` [V grounding A section 4]. NET-NEW (nothing exists except `AssetStatusEvent.SignoffRef`): the `signature` table (signer id, printed name snapshot, role, meaning, level, time, record link), one shared component.

Decision (RS: audit, roles; D9 rulings): simple level = logged-in user on a personal device; a shared device needs a fresh credential or PIN per signature; Part-11-style level is in WOM-51.
Decision: the signature stores the signer's printed name and role as at signing, not a link to a renameable profile; the meaning (for example "completed", "reviewed") is stored.
Decision: a signature on a closed or signed record is never edited or deleted; corrections are addenda (WOM-30). Signatures are human only; an API or service account cannot sign.
Decision: a role PIN counts only where policy says colleagues cannot know it; the policy text is shown to the admin, not asserted as secure.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: snapshot the printed name at signing [V grounding B1].
- Rosalie Thibodeaux [SME]: a role PIN is acceptable only if colleagues cannot know it [V].
- Priya Nair [SME]: a shared-device session ends after an admin-set idle time and the next action asks for login [V].
- The system records who signed what and when; it does not claim legal validity of a signature [SME].

## Acceptance

### WOM-25-AC1: Sign a checklist step

- **Given** a signature step on a personal device and a logged-in technician
- **When** they sign
- **Then** the signature is stored with printed name, role, meaning and time, shown on the step, and `workorders.signature.signed` is written

### WOM-25-AC2: Shared device re-authentication

- **Given** a shared tablet and a technician signing a second step in the same session
- **When** they sign
- **Then** a fresh credential or PIN is required for each signature, and a wrong credential stores nothing

### WOM-25-AC3: Who can sign (negative)

- **Given** a user without the `sign` action, a service account, and a user of organization B
- **When** each attempts to sign a step
- **Then** the first receives 403, the service account is refused, organization B receives 404, and no signature is stored

### WOM-25-AC4: Idle shared session

- **Given** a shared-device session idle past the admin limit
- **When** the next action occurs
- **Then** login is required and unsigned work on screen is kept as a draft

### WOM-25-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** they sign and the response is lost
- **Then** retry stores exactly one signature (client operation id), and the dialog fits at 320 px with a visible meaning line

## Out of scope here

Full validation support (later regulated pack). Offline signatures (Run 8).

## Test notes

backend: snapshot of name, shared-device re-auth, human-only rule. api: 403/404, idempotent replay. e2e (@phone): sign dialog.

## Run 9 amendment (AM-13)

Amended text (AM-13, Run 9; docs/requirements/run9-amendment-log.md): "Signature level is set per record type (PEN-14); the stored content is kept with a record version and a named hash algorithm and can be verified (PEN-19); the session rule is the per-session first-signing rule of PEN-21; the signer must be a human (PEN-24); non-work-order documents can be signed (PEN-25). By default Part 11 style signing asks for password and second factor at every signing; the relaxed form (full ceremony at the first signing in a session, one re-entered component afterwards) is a per-record-type setting that is off until an administrator and a second administrator set it (PEN-21, D8)."

Amended by AM-13 (Run 9); built by PEN-14 (round R2), PEN-19, PEN-21, PEN-24 and PEN-25 (round R3). The human-only rule (PEN-24) restates a rule already in this entry. Entry status unchanged; the original text above is kept as history.
