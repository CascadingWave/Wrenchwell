---
id: REF-59
title: "Certification record on the person: types, status, suspension and history"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-59 (S82 82.161(a); S84 84.102 'Certified technician'; PLT-18; D6); grounding G5 (REF-59); Run 14 Addendum RR23, RR30 (K4)"
tag: PARTIAL
decisions: ["RR23", "RR2", "RR30", "D6", "PLT-18"]
owner-overlap: "REF-60 (stamp reads the history), REF-61 (warning reads status), REF-63 (apprentice type), REF-73 (role templates, R7), REF-68 (certification missing item, R7), K4 (back-dated end date)"
screens: ["Person qualifications panel (existing, extended)", "Person picker badge (shared component)", "Assign dialog (existing, extended)"]
components: ["QualificationService (SuspendAsync, ReinstateAsync, history writes)", "QualificationStatus.Holds", "app.qualification_status_history (new)", "qualification_type.person_only (new column)", "POST /qualifications/{id}/suspend|reinstate", "GET /qualifications/{id}/status-history", "ww-person-cert-badge", "qualification_requirements content (five types)"]
---

# REF-59 - Certification record on the person: types, status, suspension and history

## Requirement

**Certification record on the person (PLT-18).** Fields: type (Type I, II, III, Universal); certifying program; certificate number; issue date; status (active, suspended, revoked, as entered by the customer); attached copy. No expiry is required (the source reserves recertification for a future notice); an optional expiry field feeds the expiry service. The customer's record is a convenience; the technician's own duty to keep the certificate copy is not moved to the product. A technician can hold several types; a status change is audited; a revoked status shows on every screen where the person is chosen.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S82 82.161(a); S84 84.102 "Certified technician"; PLT-18; D6; SME:CL

Open question (F5 file): The certificate fields on a real card (Appendix D not collected) (Q19)

## Grounding

Tag: PARTIAL. The record exists (Run 9 PEN-29/30, Run 12 S9, Run 13 R4); the gap is narrow: no `suspended` status, no status history for "as at that day", no badge on pickers.

- `app.qualification` (M004): user_id, qualification_type_id, certificate_number, issuer (used as the certifying program), issued_on, expires_on, evidence_file_id (the attached copy), status CHECK `valid, expired, revoked`; several types per person; PK (org_id,id), FORCE RLS. Service `Modules.Identity/Qualifications.cs` (AddAsync, UpdateAsync, RevokeAsync, HistoryAsync reads the audit chain). Pack provisioning creates types by normalized name (`PackQualificationRequirements.cs:78-90`).
- Revoke is terminal as built. A type with a validity cap is person-only (`Qualifications.cs:193-205`).
- `CheckAssignmentAsync` counts a qualification as held when it is not revoked and not ended (`Qualifications.cs:391`): a `suspended` value would be counted as held unless the rule is centralised.
- F5-REF-59-3 (G5): "revoked shows on every screen where the person is chosen" is NOT built; user pickers carry no badge.

Design decisions in this entry:
- Stored statuses: `valid` (shown "Active"), `suspended`, `revoked`, `expired`. Reinstate only from suspended. Revoke stays terminal (Q-R6-2).
- One holding rule `QualificationStatus.Holds` used by every reader (structural grep test).
- `app.qualification_status_history` (append-only; effective-dated; carries number, issuer, expiry as they were) written by add, update, suspend, reinstate, revoke. M273 backfills existing rows (reconstructed, labelled).
- `qualification_type.person_only`: the five refrigerant types are person-only for add, update, suspend, reinstate, revoke (API key, import, rule, sync, AI refused and audited). Conservative; ruling for Owner.
- K4 (shared with Fleet): `ended_on` within [issued_on, today plus 1 day] or 422.
- Pack content: five types by name (Type I, II, III, Universal, Apprentice (supervised)), optional expiry, no validity cap, citation property only (unverified).

## Design

- Migrations (proposed M270 status CHECK, M271 `person_only`, M272 history table, M273 backfill); table rules in the spec section 2.2.
- Routes: `POST /qualifications/{id}/suspend` and `/reinstate` (`qualifications.administer`, person-only, `RequiresOperationId().ReplayCreatedAsOk()`, reason 10 to 500, `effectiveOn` not in the future); `GET /qualifications/{id}/status-history` (`qualifications.view`); existing add, update and revoke write history.
- Events: `identity.qualification.suspended`, `identity.qualification.reinstated`, `identity.qualification.refused` (own transaction); legacy `qualification.added|updated|revoked` keep their names and gain `history_id`.
- People reads (`/pack-records/people`, the user lookup the pickers use) gain `certification {state, types[]}`, only where the pack is on at the site, no numbers. Component `ww-person-cert-badge` is used in the assign dialog, record pickers and the user list.
- Retention: history rows follow the qualification; policy 36 months from created (spec 3.2).
- RS: all ids resolve under RLS; foreign and unknown ids give one 404 body; the history table is tenant data under FORCE RLS.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): the record is the customer's convenience, not the evidence of certification; say so on the screen and never write "verified" or "certified" as a product claim [INF].
- Walter (plant engineer lens): a suspended technician must look different from a revoked one on the dispatch screen, or the planner will not trust the badge [INF, U].

## Acceptance

### REF-59-AC1: a technician holds several types (source acceptance)
- **Given** organization Alpha with the refrigerant pack on at Plant 2 and Hannah Pruitt holding `qualifications.administer`
- **When** Hannah adds for Dana Whitfield a "Refrigerant technician Type I" (program "Program A", number T1-00212, issued 2024-05-02) and a "Refrigerant technician Type II" (number T2-00417, issued 2025-02-03, no expiry), each with an attached copy
- **Then** both are saved with status Active, two `qualification.added` rows and two history rows (`added`) exist, Dana's panel lists both, and no expiry is required

### REF-59-AC2: suspend, reinstate and the history (status change audited)
- **Given** Dana's Type II (active since 2025-02-03)
- **When** Hannah suspends it effective 2027-05-10 with reason "Program notice received", then reinstates it effective 2027-05-24 with reason "Program lifted the suspension"
- **Then** the stored status goes `valid`, `suspended`, `valid`; `identity.qualification.suspended` and `.reinstated` are written in the same transactions as two history rows; `GET .../status-history` returns four rows in order with `recordedAt` from the DB clock; an assignment check on 2027-05-12 reports Dana's Type II as suspended (not held)

### REF-59-AC3: revoked shows wherever the person is chosen
- **Given** Marcus Oyelaran's only certification, a Type I, revoked on 2027-06-01
- **When** a planner opens the assign dialog for a leak inspection, a record form opens the performer picker, and the user list is read
- **Then** each shows Marcus with the badge "Revoked" (and Dana with "Type I, Type II"), no certificate number appears in any picker response, and a revoked qualification cannot be suspended or reinstated (409 `qualification_status_conflict`)

### REF-59-AC4: non-person actors, missing right and another organization (negative, cross-org)
- **Given** a Bravo administrator, Omar Haddad on the technician baseline (no `qualifications.administer`), an API key of Alpha, and a rule action
- **When** Omar posts suspend for Dana's Type II, the API key and the rule each try to add a Type II for Marcus, and the Bravo administrator posts suspend for Dana's qualification id
- **Then** Omar gets 403, the API key and the rule are refused 403 `regulated_action_person_only` with `identity.qualification.refused` written in its own transaction and no qualification created, and the Bravo administrator gets 404 with the same body as an unknown id; negative control NC1 (Hannah suspends, 200) and NC2 (Hannah reads the history, 200)

### REF-59-AC5: replay and concurrency
- **Given** Dana's Type II active and operation id OP-1
- **When** Hannah sends the same suspend with OP-1 five times, and separately two administrators suspend the same active qualification at the same moment with different operation ids
- **Then** the five replays return the first result with one history row and one audit row; of the two concurrent requests one succeeds and the other gets 409 `qualification_status_conflict`, and a failing audit writer rolls back the status change and its history row

### REF-59-AC6: dates, back-dating and the K4 window
- **Given** Dana's Type I issued 2024-05-02 and today 2027-06-10
- **When** Hannah suspends with `effectiveOn` 2027-06-15 (future), sets `ended_on` 2024-01-01 (before issue), sets `ended_on` 2027-06-09 with a reason, and separately enters a suspension effective 2027-06-01 without a reason
- **Then** the future date is 422, the `ended_on` before issue is 422 `ended_on_out_of_range`, the in-window end date is saved, the suspension without a reason is 422, and the same suspension with a reason is saved with `recordedAt` 2027-06-10 after `effectiveOn` 2027-06-01 so the history shows it was entered later

## Deferred

A "correct status" action for a revocation entered in error (Q-R6-2); an expiry-based status history row (expiry is computed); the permission area and role templates (REF-73, R7); the data-quality item "certification missing on a record" (REF-68, R7).
