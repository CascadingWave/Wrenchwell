---
id: SAF-29
title: "Responsibility review per employee"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-29 (Must, Pack-1); CORE GAP G15"
tag: REUSE
decisions: ["Addendum S5", "Addendum S13", "Addendum S14", "Addendum S25", "Addendum S27"]
owner-overlap: "PEN-27 multi-person acknowledgment, PEN-25 sign-only accounts, SAF-34 roster source (R1), SAF-28, SAF-33 dashboard tile"
screens: []
components: []
---

# SAF-29 - Responsibility review per employee

## Requirement

Full source text of the row: "**Responsibility review per employee.** Where lockout is used, the record shows a review between the inspector and **each authorized employee** of that employee's responsibilities under the procedure; a group meeting may be recorded once for all attendees, and the system still lists each attendee by name. An authorized employee who is absent stays on the list as "not yet reviewed" and the item shows on the dashboard until reviewed or the user is removed from the procedure with a reason."

Priority cell: Must (Pack-1). Source cell: REG [V] 1910.147(c)(6)(i)(C); OSHA directive paragraph 5.a(1) (group meetings satisfy it). Open question cell: Is the group meeting acceptable as one signature, or must each attendee acknowledge (see CORE GAP G15)?

## Grounding

Tag: REUSE for the record behavior (PEN-27 group slot); the dashboard item uses the tile hook of SAF-33 (this round). NET-NEW in this row: pack data only (slot rule, roster seeding, tile).

Evidence (G4):
- Group slot: `signature_slot_rule.signer_mode='group'`, `min_signers`, roster `app.record_slot_assignment`; completion `RecordSigning.cs:~395-402` (`Complete`: group = `min_signers` reached, else every active roster person signed, non-empty roster).
- Each person signs once: unique `(subject, slot_no, signer_user_id)`; withdrawal with reason; pending list `GET /records/{recordId}/signatures/pending`; events `records.slot.completed` (`RecordSigning.cs:316`), `records.slotassignment.assigned`, `records.slotassignment.withdrawn`.
- Tests `INT/Run9/R3GroupAckTests.cs`.
- No dashboard tile reads the pending list (`DashboardService.cs:40-50`: list tiles are code).

SAF findings carried for this row (G4):
- Residual: people with no login need a sign-only account (PEN-25); each signs individually. "Group meeting recorded once" is not a single signature: each attendee acknowledges. This answers the F1 open question (ruling S13).
- F1 "shows on the dashboard until reviewed" is the pending list per record; no tile exists until SAF-33 registers one.

## Design

- Slot 1 `review` of `lockout_inspection` (SAF-28): `signer_mode` group, `min_signers` null (every active roster person), meaning `responsibilities_reviewed`, level per record type. The roster is seeded at record creation from SAF-34 qualifications: scoped to the procedure document, role `authorized` (and `affected` when SAF-30 applies), in force on the inspection date, as `record_slot_assignment` rows (`records.slotassignment.assigned`). A user with `pack_records.edit` can add a person (assignment) or withdraw one with a reason of 3 to 1000 characters.
- A group meeting is recorded once as the record's `method`/`occurred_at` plus one acknowledgment per attendee, each on the attendee's own device or a sign-only account (PEN-25); the record lists every attendee by name with time.
- Absent employee stays "not yet reviewed" in the pending list. Certification (slot 2) does NOT wait for the pending reviewers (default consistent with SAF-31: the certificate states what was done); the certificate and the signed content list only the attendees who had acknowledged at signing, and the pending count. Slot data attribute `allow_after_lock` (additive core attribute in the slot rule, `app.signature_slot_rule`, new migration, number assigned at build) lets slot 1 acknowledgments continue after the record is locked (S5f): the signed fields never change, the later acknowledgment is a new append-only `record_signature` row at the same record_version, shown as "reviewed after certification on <date>".
- Removal from the procedure: withdrawal of the roster assignment with a reason (existing event); ending the person's authorized qualification is done in SAF-34 and the record shows both. A withdrawn person leaves the pending list and stays listed as "removed, reason".
- Dashboard tile `safety.reviews_pending` (manifest key `dashboard_tiles`, S25): count of active roster assignments with no signature on lockout_inspection records of the user's sites; "not set up" if the source is absent.
- Endpoints (existing, area `pack_records` and the PEN-27 routes): `GET /records/{recordId}/signatures/pending` (view), `POST /pack-records/{id}/sign` (`pack_records.sign`, body slot_no 1), assignment add and withdraw (`pack_records.edit`). No new route.
- Audit: existing `records.packsignature.signed`, `records.slot.completed`, `records.slotassignment.assigned`, `records.slotassignment.withdrawn`; new `records.inspection.reviewed` per attendee acknowledgment (same transaction as the signature).
- Retention: signatures follow the parent record type (keep). Refusals (S27): AI, rules and imports cannot acknowledge for a person. RS: signatures, identity (sign-only accounts), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: one signature for a crowd is a weak record; each attendee acknowledging by name is the better answer to the auditor, and the product does not decide that the group meeting is enough.
- Rosalie Thibodeaux [SME]: a technician in gloves will not log in to acknowledge; the sign-only account and the supervisor's tablet must make it a few taps.

## Acceptance

### SAF-29-AC1: group meeting, each attendee by name (source acceptance)
- **Given** the open record for ECP-014 with a seeded roster of Alice Reyes, Greg Ota and Hana Lund (authorized, in force on 2027-02-10) and the meeting held 2027-02-10 14:00 America/Chicago
- **When** Alice and Greg each acknowledge slot 1 on their own sessions and Hana is absent
- **Then** two `record_signature` rows exist (slot 1), the record lists Alice and Greg with times, Hana shows "not yet reviewed", the slot is not complete, and `records.inspection.reviewed` was written twice

### SAF-29-AC2: absent stays on the dashboard, then removal with a reason
- **Given** the state of AC1 and tile `safety.reviews_pending` showing 1 for Plant 1
- **When** on 2027-02-12 Hana acknowledges after certification, and separately in another record a roster user Ivo Sandoval is withdrawn with reason "Transferred to Plant 3 on 2027-02-01"
- **Then** the tile falls to 0 after Hana's acknowledgment (shown "reviewed after certification on 2027-02-12"), Ivo leaves the pending list and stays listed as "removed, reason shown", and `records.slotassignment.withdrawn` was written; a withdrawal with a 2-character reason is refused 422 `reason_required`

### SAF-29-AC3: only a rostered person can acknowledge (negative)
- **Given** the roster of AC1 and Dana Okafor, who is not on it
- **When** Dana calls `POST /pack-records/{id}/sign` for slot 1, and a rule with action `set_field` tries to mark Hana reviewed
- **Then** Dana is refused with the PEN-27 not-on-roster error (the test asserts the code PEN-27 returns), the rule is refused with `actor_kind` rule and audited; no signature row is created; a second acknowledgment by Alice returns the unique-signature conflict (409) and no second row

### SAF-29-AC4: isolation with a negative control
- **Given** the record in Alpha, an administrator of organization Bravo, and an Alpha user without Plant 1 access
- **When** each calls `GET /records/{recordId}/signatures/pending`
- **Then** both get 404 with the same body as an unknown id; the dashboard tile for the Plant 2 user counts none of Plant 1's assignments; control NC1 an Alpha Plant 1 `pack_records.view` user reads the pending list (200)

### SAF-29-AC5: audit atomic and concurrent acknowledgment
- **Given** Alice sending the same acknowledgment twice with `X-Client-Operation-Id` 0192f0aa-2900-7000-8000-000000000001, and a forced audit failure
- **When** the requests run
- **Then** one signature and one `records.inspection.reviewed` row; the second call returns the first result (200); in the failing case no signature row exists

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
