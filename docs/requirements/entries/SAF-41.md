---
id: SAF-41
title: "Group lockout"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-41 (Should, Pack-2; REG 1910.147(f)(3)(i), (f)(3)(ii)(A) to (D); OSHA directive paragraphs 7 and 8); no CG id; grounding G5.md"
tag: REUSE
decisions: ["Addendum S16", "S5", "S22", "S27", "SFD5"]
owner-overlap: "PEN-27 (group slots, roster), PEN-25 (sign-only outside persons), SAF-37, SAF-39, SAF-42"
screens: ["Lockout record detail (participants panel)"]
components: []
---

# SAF-41 - Group lockout

## Requirement

Full source text (verbatim, F1 file row SAF-41):

> **Group lockout.** A group record names the responsible authorized employee, lists every participant, and shows each participant's personal device applied (on start) and removed (on stop), so the responsible person sees each member's exposure status. Where several crews are involved, one authorized employee is named as overall coordinator.

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: REUSE (group slot, roster, pending read), with one NET-NEW detail: the participant and device rows are entries of S5 and the roster for the second slot is copied by the service. No new table.

- PEN-27 Resolved: `signature_slot_rule.signer_mode = 'group'` with `min_signers` (`M095:111-131`), roster `record_slot_assignment` (`M095:161-194`), `AssignAsync` (`RecordSigning.cs:499-532`, event `records.slotassignment.assigned`), withdraw with reason (`:534-549`), completion event `records.slot.completed` (`event-catalog.md:875`), pending list `GET /pack-records/{id}/signatures/pending` (`SigningR3Endpoints.cs:58`).
- Outside crews sign through sign-only accounts bound to record type and slot with a maximum age (`M095:234-285`, `AssignAsync` lines 510-516).
- Fixture `test_pack_safety_meeting` (slot 1 group) exists only in tests (`R3SigSupport.cs:31,90`).
- A technician cannot sign or be assigned unless granted (`TenantProvisioning.cs:57-69`, finding 3); the Authorized Employee template (S22) fixes that.

SAF findings: (1) "applied (on start) and removed (on stop)" is two group slots and slot 3 opens only when slot 2 is complete (PEN-27 design), so one member could not sign "removed" before every roster member signed "applied"; slots here are `required = false` so nothing blocks, and the control is the entry rows; (2) "one overall coordinator" is enforced by nothing in the product, so it is an entry convention. (3) PEN-27 SAF-27b: one signature per person per slot; a person who leaves and rejoins needs a new participant entry, not a new signature.

## Design

- `lockout_record.fields.group_mode` true. Manifest `signature_slot_rules` for `lockout_record`: slot 1 single "responsible authorized employee" (SAF-42 uses it), slot 2 group "applied", slot 3 group "removed", all `required` false, `min_signers` 1. A slot signature is a participation attestation; later changes live in entries, so a signed version reading "not current" is expected and shown as "signed at version n".
- Entry kinds: `participant` (user id, `crew` text, joined_at; unique per record and user while active), `responsible` (role `responsible` or `coordinator`, user id, current or transferred; one current per role per record), and the per-participant `device` entries of SAF-37 (each under its own user). Joining is self-service: a user adds themself (`POST /lockout-records/{id}/participants`, edit); the service assigns them to slots 2 and 3 in the same transaction (`records.slotassignment.assigned`). Another person cannot be added by a participant (422 `entry_actor_is_caller`); the responsible employee can ask an outside person to sign through a sign-only account (PEN-25) bound to slot 2 and 3.
- Leaving before any device applied: `POST /lockout-records/{id}/participants/{entryId}/leave` (edit) withdraws the slot assignments with a reason; leaving with an applied device is 409 `participant_has_applied_device`.
- Exposure view: `GET /lockout-records/{id}` returns per participant: devices applied, devices removed, `exposed` true when any device is `applied`. Where participants carry more than one `crew` and no `coordinator` entry exists, the detail shows a warning "No overall coordinator named"; nothing is blocked.
- Audit: `records.lockoutentry.participant_joined`, `records.lockoutentry.participant_left`, `records.lockoutentry.responsible_named` (shared with SAF-42), plus the existing slot assignment and slot completion events.
- Endpoints permission: `pack_records.edit` for entries, `pack_records.sign` for slots 2 and 3 through the existing sign route.
- Thin screen: participants panel on the lockout detail; sign-only account creation stays the existing PEN-25 admin screen.
- RS: roles (template), identity (each participant their own entry), isolation, audit, external accounts (PEN-25 scope reused, no new account kind).

## SME lens notes

- Walter Fontaine [SME]: the responsible employee needs a live list of who is still exposed; that list is the point of the group rule.
- Rosalie Thibodeaux [SME]: eight people on one tablet will not each sign in; accepted as a limit of the working default (each person records their own device); batch capture is not built.

## Acceptance

### SAF-41-AC1: group of three with their own devices

- **Given** lockout record LR-0009 on WO-1051 (Plant 1, group_mode true), Ana Ruiz named `responsible`, and Ben Okafor, Cole Ames and Ana as participants
- **When** each applies their own device on 2027-03-08 between 07:12 and 07:31 local and later removes it
- **Then** the exposure view shows three participants, three devices, `exposed` true until each removal is recorded, and the roster for slots 2 and 3 holds the same three people

### SAF-41-AC2: cannot add or remove another person (negative)

- **Given** Ben signed in and Cole not yet a participant
- **When** Ben posts a participant entry for Cole's user id, and Cole later tries to leave with device C-077 still applied
- **Then** the first is 422 `entry_actor_is_caller`; the second is 409 `participant_has_applied_device` ("Remove your device before leaving the group."); no row changes

### SAF-41-AC3: coordinator convention is a warning

- **Given** participants from two crews ("Press crew", "Electrical crew") and no coordinator entry
- **When** Ana opens the detail and then names Dev Patel as `coordinator`
- **Then** the first read carries warning "No overall coordinator named" and the second does not; no action was refused

### SAF-41-AC4: tenant and site isolation with negative control

- **Given** LR-0009 at Plant 1, a Bravo administrator and an Alpha user at Plant 2
- **When** each calls `GET /lockout-records/{id}` and the participants route
- **Then** both get 404 and see no participant names; negative control NC1: Carla (Plant 1, 200); NC2: Cole joins as himself (201)

### SAF-41-AC5: idempotent join, concurrent joins, audit

- **Given** Cole joins with `X-Client-Operation-Id` 0192f0aa-4100-7000-8000-000000000001 twice, and Cole and Ben join at the same moment
- **When** the requests run
- **Then** one participant entry and one `records.lockoutentry.participant_joined` row exist for Cole, the repeat returns the same entry, and both joins succeed with two separate rows; a forced audit failure leaves no entry and no roster row

## Deferred

- Batch scan of eight personal devices on a shared tablet is not built (accepted default: each person records their own device). Offline capture follows SAF-37 Deferred.

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.

