---
id: REF-63
title: "Apprentice and the supervising certified technician"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-63 (S82 82.161(a)(2)); grounding G5 (REF-63); Run 14 Addendum RR23"
tag: PARTIAL
decisions: ["RR23", "D6", "RF9"]
owner-overlap: "REF-60 (stamp and supervisor_cert), REF-09 (transactions, R2), REF-49 and REF-43/44 (records with performer, R4/R5), REF-68 (apprentice list, R7)"
screens: ["Record forms and quick add (supervisor picker)", "Person qualifications panel (Apprentice type)", "Warning banner"]
components: ["qualification type 'Apprentice (supervised)'", "layout fields supervisor and supervisor_cert", "PerformerQualificationStamper (apprentice rules)", "ww-person-cert-badge (Apprentice)"]
---

# REF-63 - Apprentice and the supervising certified technician

## Requirement

**Apprentice.** An apprentice may perform work that could release refrigerant only if closely and continually supervised by a certified technician. The role "apprentice" is recorded on the person; each record by an apprentice names the supervising certified technician. A missing supervisor shows a warning. An apprentice's transaction without a supervisor is saved, flagged and listed.

Priority (F5 file): Should (Pack-1)

Source (F5 file): S82 82.161(a)(2); SME:CL, WF

Open question (F5 file): none

## Grounding

Tag: PARTIAL. Person role and record field patterns exist; the supervisor-must-be-certified check is net-new and small (G5 REF-63).

- Layout field kind `user_ref` and the people list (`PackManifestValidation.cs:20`, `PackRecordEndpoints.cs`, `PackRecordPeople.cs`); `required_at` per field blocks a save (`:489`), which contradicts "saved, flagged and listed": so `supervisor` must NOT be `required`.
- Qualification type used as a role marker (Run 9 `role_code`, Run 12 procedure roles). "Apprentice" is the qualification type "Apprentice (supervised)" with no certificate fields required.
- The named supervisor's standing at that day is read by the same stamper (REF-60): a second stamp.

Design (spec 2.6):
- Role `apprentice` when the performer holds an active Apprentice qualification on the as-at date and no active certified type; if the same person also holds an active certified type, role is `certified` and the apprentice rules do not apply.
- Apprentice with no `supervisor`: flag `apprentice_no_supervisor`, warning, record saved, listed (REF-68). Supervisor without an active certified type on the date: flag `supervisor_not_certified`. Supervisor equal to the performer: flag `supervisor_is_performer` (saved, never refused, Q-R6-7).
- Fields on every performer-bearing record and columns on pack-own tables: `supervisor` and `supervisor_cert` (and `supervisor_user_id`).
- The product never says that supervision "was close and continual"; it records who was named and what they held that day.

## Design

- No table, no migration (the types are content; stamp columns are R2's).
- Content: type "Apprentice (supervised)" (`person_only`, no evidence, no expiry required).
- Events: none new; the record's `created` event carries the supervisor stamp and flags.
- RS isolation: supervisor ids resolve under RLS; a foreign id is 404.
- Screens: supervisor picker with the badge; banner text "Saved. No supervisor named for this apprentice; listed for review."

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): an apprentice with a blocked save is an unrecorded addition; save, flag, list [INF].
- Technician lens: on a call-out the supervisor is often in the next room; make the picker one tap, default to nobody rather than to the poster [INF, U].

## Acceptance

### REF-63-AC1: an apprentice's transaction without a supervisor is saved, flagged and listed (source acceptance)
- **Given** Tom Keane holding only an active "Apprentice (supervised)" qualification and appliance RA-114
- **When** Tom posts a refrigerant addition of 4 lb 8 oz with no supervisor
- **Then** the transaction is saved, its stamp has role `apprentice` and flag `apprentice_no_supervisor`, the response carries a `stampWarnings` entry, and the flag is readable for the data-quality list (REF-68)

### REF-63-AC2: a named certified supervisor is stamped as at that day
- **Given** Dana Whitfield's Type II active on 2027-07-09 and Tom's transaction with occurred-at 2027-07-09 naming Dana
- **When** the transaction is saved
- **Then** the record holds `supervisor` Dana and `supervisor_cert` with Type II, number and status active as-at 2027-07-09, no flags; a later revocation of Dana's Type II does not change it

### REF-63-AC3: supervisor not certified, or the apprentice supervising themself
- **Given** Marcus Oyelaran with no active certification and Tom Keane
- **When** Tom posts one transaction naming Marcus as supervisor and another naming Tom
- **Then** both are saved, the first with flag `supervisor_not_certified` and the second with `supervisor_is_performer`, each listed

### REF-63-AC4: a person with a certified type is not treated as an apprentice
- **Given** Lena Brandt holding both Apprentice (supervised) and an active Type I
- **When** Lena posts a transaction with no supervisor
- **Then** the stamp role is `certified`, there are no apprentice flags, and the record is saved

### REF-63-AC5: other organization, replay and layout rule (negative, cross-org, replay)
- **Given** a Bravo user Zoe Marchetti, Tom's transaction operation id OP-12, and the shipped layouts
- **When** Tom names Zoe as supervisor, then posts OP-12 five times naming Dana, and the structural scan reads every performer-bearing layout
- **Then** naming Zoe is 404 and nothing is saved; the five posts give one row and one stamp; the scan finds `supervisor` optional (never `required_at`) and `supervisor_cert` immutable on every such layout; negative control NC1 (naming Dana, 200) and NC2 (omitting the supervisor, saved with the flag)

## Deferred

The apprentice and missing-supervisor list (REF-68, R7); any rule that blocks an apprentice from a work type (the product warns and records only).
