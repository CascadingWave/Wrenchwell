---
id: SAF-47
title: "Confined-space entry permit template"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-47 (Must, Pack-1); CG G1; G3 grounding SAF-47"
tag: PARTIAL
decisions: ["Addendum S17 (b), (c), (e)", "Addendum S5 (a)", "Addendum S1", "Addendum S27", "Addendum S23", "SFD7", "D4a"]
owner-overlap: "SAF-01, SAF-48, SAF-51, SAF-54 (deferred, entrants log), SAF-13 (customer chooses families), PEN-34"
screens: ["Permit detail (new, scr-prm-detail)", "Permit prepare (new, scr-prm-new)"]
components: []
---

# SAF-47 - Confined-space entry permit template

## Requirement

Full source text: "**Confined-space entry permit template.** The template has fields for each item the entry permit must identify: (1) space to be entered; (2) purpose; (3) date and authorized duration; (4) authorized entrants by name or by a roster or tracking reference; (5) attendants by name; (6) entry supervisor by name with signature or initials of the supervisor who authorized entry; (7) hazards; (8) measures to isolate and to eliminate or control hazards (can link a lockout record); (9) acceptable entry conditions; (10) results of initial and periodic tests with tester name or initials and time; (11) rescue and emergency services and means to call them; (12) communication procedures; (13) equipment (PPE, testing, communication, alarm, rescue); (14) other information needed; (15) additional permits issued (for example hot work). The template is **legally required by default** (hard stop). The administrator can add fields, never remove these 15. **Acceptance:** Given a confined-space permit with an empty field (4), when the supervisor tries to sign, then signing is refused and the empty field is named."

## Grounding

Tag: PARTIAL. REUSE: `fields_schema` types text, number, date, choice; signer slots; hard stop (`legally_required`); permit link for item 15; qualification check at slot signing. NET-NEW: draft with empty fields and required check at signing, locked fields, datetime and person kinds, post-signature entries for items 4 (late entrants) and 10, shipped starter.

- Required enforced at create and update, `PermitService.cs:53-68`, `:148-167`; `SignSlotAsync` (`:178-285`) never reads fields (G3).
- Fields freeze at first signature: `permit_signed_fields_frozen` (`PermitService.cs:155-159`).
- Field kinds: `PermitRules.FieldTypes` (`PermitRules.cs:29`); `date` parses `yyyy-MM-dd` only; no datetime, user or list kind.
- No locked-field concept: `PermitFieldDef(Key, Label, Type, Required, Choices)` (`PermitR5Contracts.cs:62`).
- Hard stop honoured, no override: `StartGateContracts.cs:58`.
- `permit_link.target_kind` is work_order or permit only (`M099:162`); item 8 lockout link arrives with SAF-37 to 44 (R5).

SAF findings: (i) F1 assumes a permit can be prepared with an empty field and refused at signing; the engine refuses at create and update (so SAF-48a could not hold a draft); (ii) entrants by roster and test results with tester and time do not fit the four field types; (iii) nothing prevents an administrator removing a field.

## Design

Rulings: S17 (b), (c), (e); S5 (a) (datetime, user_ref kinds on the same pattern); S1. RS: permits are regulated records. Details: spec sections 2, 3, 5.

- Starter template `cse_entry` (pack manifest) with 15 locked fields (`locked: true` in `fields_schema`): `space` (text, required), `purpose` (text, required), `entry_date` (date, required; the authorized duration is the permit's `requested_duration_minutes`, SAF-48), `entrants` (text, required: names or a roster or tracking reference), `attendants` (text, required), `entry_supervisor` (person, required, `role_code` `entry_supervisor`), `hazards` (text, required), `isolation_measures` (text, required, may name a lockout record), `acceptable_conditions` (text, required), `test_results` (text, `post_sign` true: each initial and periodic result is a `permit_field_entry` with tester and time), `rescue_services` (text, required), `communication` (text, required), `equipment` (text, required), `other_information` (text, required, "none" allowed), `additional_permits` (text, required, "none" allowed; open links are listed beside it). Two non-locked extras: `entrants_added` (text, `post_sign`, `counts_entrants` true) and `problems_noted` (text, `post_sign`, SAF-48g). `legally_required` true, `hard_stop` true. Labels are structure only; the safety person edits the starter.
- Draft with gaps (S17b): `POST /permits` and `PUT /permits/{id}` save with empty fields. A required non-post_sign field empty at the first slot signature refuses 422 `permit_field_required`, body names the field key and label ("Enter Authorized entrants before signing") and lists every empty required field, not only the first.
- Named supervisor: the signer of slot 1 must be the user named in `entry_supervisor`; otherwise 403 `permit_signer_not_named`. The `person` kind accepts only a user who holds the field's `role_code` at the site (S17e), 422 `permit_person_role_missing`.
- Locked fields: publishing a version of a pack-owned template that drops, retypes or un-requires a locked field of the prior published version is refused 422 `permit_locked_field_missing` naming the key; adding fields is allowed.
- Post-sign writes (S17c): after the first slot signature only `post_sign` fields accept `POST /permits/{id}/entries` (append-only `permit_field_entry`); `PUT /permits/{id}` on other fields stays 409 `permit_signed_fields_frozen`.
- Audit: `workorders.permit.field_entered` (field key, entry id, tester label) per entry; signing events unchanged. Retention: `permit_field_entry` is a regulated record type following `work_order_permit` (purge false).
- Screens: `scr-prm-new` (prepare, drafts allowed), `scr-prm-detail` (fields, entries table, slot signing); no novel design, existing form and detail patterns.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: an auditor looks for the periodic test results with the tester and the time; a free-text blob edited after the fact is useless, so append-only entries are the evidence.
- Rosalie Thibodeaux [SME]: the attendant adds names at the hatch with a phone in a glove; one short entry per name, not a form reopen.

## Acceptance

### SAF-47-AC1: empty field (4) refuses signing, names the field

- **Given** permit "P-0012" on `cse_entry` v1 at Plant 1 (America/Chicago), prepared on 2027-03-02 with `entrants` empty and the supervisor Dana Reyes named in `entry_supervisor`
- **When** Dana signs slot 1
- **Then** 422 `permit_field_required` naming "Authorized entrants" (field `entrants`); no signature row exists; the draft itself saved without error earlier

### SAF-47-AC2: removing a locked field is refused (negative)

- **Given** version 1 published and a draft version 2 without the field `rescue_services`
- **When** an administrator publishes version 2
- **Then** 422 `permit_locked_field_missing` ("Field rescue_services is required by the template and cannot be removed"); adding a field `air_monitor_id` to the same draft publishes

### SAF-47-AC3: post-signature entries and frozen fields

- **Given** P-0012 with `entrants` filled and slot 1 signed 2027-03-02 08:10 (America/Chicago)
- **When** the attendant adds `test_results` "O2 20.9 percent, LEL 0, tester J.M." at 08:15 and Luis tries to change `hazards`
- **Then** the entry is stored as `permit_field_entry` seq 1 with entered_by, entered_at and the tester label; the change to `hazards` is 409 `permit_signed_fields_frozen`; a second result at 12:00 is seq 2 and seq 1 is unchanged

### SAF-47-AC4: wrong signer (negative)

- **Given** `entry_supervisor` names Dana Reyes
- **When** Mei Okafor, who holds the role, signs slot 1
- **Then** 403 `permit_signer_not_named`; no signature

### SAF-47-AC5: tenant isolation with negative control

- **Given** P-0012 of Alpha, a Bravo user, and an Alpha user whose sites exclude Plant 1
- **When** each calls `GET /permits/{id}` and `POST /permits/{id}/entries`
- **Then** both get 404, same body as an unknown id, no row and no entry created; NC1 reads P-0012 as an Alpha user at Plant 1 (200), NC2 adds an entry as that user (201)

### SAF-47-AC6: entries audited in the same transaction, idempotent

- **Given** the header `X-Client-Operation-Id` 0192f0aa-4700-7000-8000-000000000012 on an entry request
- **When** it is sent twice, and once with the audit writer forced to fail
- **Then** one `permit_field_entry` row and one `workorders.permit.field_entered` row; the repeat returns the same entry (200); in the failing case no entry row exists

### SAF-47-AC7: hard stop by default

- **Given** `cse_entry` v1 as loaded
- **When** a work order requiring this template is started without a current signed permit
- **Then** start is refused with the existing hard-stop message and no override action is offered

## Deferred

Authorized-entrant entry log with times (SAF-54) is not built this run (S29). Lockout record link on item 8 waits for the R5 `permit_link` target `lockout`; until then item 8 is text.

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: practitioner reading of the starter confined-space fields and counsel question on cancel when the supervisor is off shift (S30). The orchestrator closes after merge.
