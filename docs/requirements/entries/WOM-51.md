---
id: WOM-51
title: "Signature levels: simple and Part 11 style"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 128; REG 21 CFR 11.50, 11.70, 11.200, 11.300; decision D12; Run 3 Architecture Addendum D9"
parent: "WOM-51 (Module A). Depends on WOM-25, WOM-03, the A9 map, authentication (PLT-13, 14, 19)."
decisions: ["D9", "D12", "D10"]
owner-overlap: "WOM-51 owns the level rules; WOM-25 owns capture and storage; the authentication service owns credentials and lockout"
screens: ["scr-sig-dialog"]
components: []
---

# WOM-51 - Signature levels: simple and Part 11 style

## Requirement

Full source row text (Module A line 128): "**Signature levels** (D12): simple (logged-in user; name, time and meaning recorded) and Part 11 style (full credentials at the first signing in a session, at least one component afterwards, per 11.200(a)(1)(i)). Core also has password aging, failed-login alerts and signature-to-record linking. Full validation support is a later regulated pack."

Screen: scr-sig-dialog (the same dialog shows the level in force). Permission area: `work_orders` with the sensitive `sign` action; the level comes from the closeout level of the work order type (A9 map).

REUSE: password and failed-login handling in the identity module (lockout, MFA, passkey) and the audit alert path [V grounding A sections 2, 4]. NET-NEW: the `level` field on `signature`, the per-session first-signing state, the signature-to-record link (record id and row version hash).

Decision (RS: audit, roles; Addendum D9 ruling of three conflicting rules): simple = logged-in user on a personal device, a fresh credential or PIN per signature on a shared device; Part-11-style = full credentials at the first signing in a session and at least one component afterwards, as written in the row. The wording of D12 is updated to match.
Decision: the level follows the customer policy for the type, not the industry; Part 11 does not apply to food records.
Decision: password aging and lockout must not lock a technician out at 3 a.m.; an administrator can reset, and failed-login alerts go to administrators.
Decision: full validation support is not claimed; screens say "recorded", not "validated".

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: Part 11 does not apply to food records, so level follows customer policy [V grounding B1].
- Priya Nair [SME]: aging and lockout must not lock a technician out at 3 a.m.; lockout events alert administrators [V].
- The regulatory text above is cited from the requirement row; no one has validated Part 11 conformance [U].
- Rosalie Thibodeaux [SME]: a second signing in the same session needs one component only, which keeps the field flow short [INF].

## Acceptance

### WOM-51-AC1: Simple level records name, time and meaning

- **Given** a work order type mapped to the simple level
- **When** a logged-in user signs
- **Then** name, time and meaning are recorded, the level simple is stored, and the signature is linked to the record version

### WOM-51-AC2: Part 11 style credentials

- **Given** a type mapped to the Part-11-style level
- **When** the first signing in a session occurs, then a second signing
- **Then** full credentials are required the first time and at least one component the second, and `workorders.signature.signed` records the level

### WOM-51-AC3: Failed attempts and permission (negative)

- **Given** repeated failed credentials at signing, a user without the `sign` action, and a user of organization B
- **When** each attempts to sign
- **Then** an alert is raised after the configured number of failures, the unpermitted user receives 403, organization B receives 404, and nothing is stored

### WOM-51-AC4: Signature stays linked to its record

- **Given** a signed record that later receives an addendum
- **When** the signature is viewed
- **Then** it shows the record version signed, and the record is not altered by the addendum

### WOM-51-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** the credential step times out
- **Then** the dialog shows a clear Retry, the entered meaning is kept, no signature is stored until success, and a retry stores exactly one

## Out of scope here

Full validation support and regulated record packs (later). Offline signing (Run 8).

## Test notes

backend: level resolution from type map, first-signing state, lockout alert. api: 403/404. e2e (@phone): both levels. Update the D12 wording in the decision register.

## Run 9 amendment (AM-13)

Amended text (AM-13, Run 9; docs/requirements/run9-amendment-log.md): "Signature level is set per record type (PEN-14); the stored content is kept with a record version and a named hash algorithm and can be verified (PEN-19); the session rule is the per-session first-signing rule of PEN-21; the signer must be a human (PEN-24); non-work-order documents can be signed (PEN-25). By default Part 11 style signing asks for password and second factor at every signing; the relaxed form (full ceremony at the first signing in a session, one re-entered component afterwards) is a per-record-type setting that is off until an administrator and a second administrator set it (PEN-21, D8)."

Amended by AM-13 (Run 9); built by PEN-14 (round R2), PEN-19, PEN-21, PEN-24 and PEN-25 (round R3). The human-only rule (PEN-24) restates a rule already in this entry. Entry status unchanged; the original text above is kept as history.
