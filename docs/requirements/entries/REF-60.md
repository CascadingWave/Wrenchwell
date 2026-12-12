---
id: REF-60
title: "Certification is stamped on each record, as it was that day"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-60 (S84 84.106(c)(1), (d)(1), (g)(2), (l)(2); PR03 4.6); grounding G5 (REF-60); Run 14 Addendum RR23, RR5"
tag: PARTIAL
decisions: ["RR23", "RR5", "RR3", "FL4"]
owner-overlap: "REF-09 (transactions, R1/R2), REF-11 (contractor stated certification, R2), REF-42 to REF-44 (leaks, tests; R4), REF-49 (leak inspection, R5), REF-63 (supervisor stamp), REF-68 (stamp flags, R7), REF-72 (offline occurred-at, R7), REF-59 (history)"
screens: ["Pack record forms (performer, supervisor, stamp chips)", "Quick add (R7) and transaction screens (R2)", "Warning banner after save"]
components: ["IPerformerQualificationStamper (Identity.Contracts)", "PerformerQualificationStamper", "prefill source performer.qualification:*", "layout field kind stamp", "PackRecordSnapshots.FillAsync", "GET /users/{id}/certification-as-at", "records.performerstamp.restamped"]
---

# REF-60 - Certification is stamped on each record, as it was that day

## Requirement

**Certification is stamped on each record.** Every transaction, leak inspection, verification test and leak repair stores the performer's name, certification type and number as they were that day; a later revocation or renumbering does not change old records.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(c)(1), (d)(1), (g)(2), (l)(2); PR03 4.6; SME:CL, WF

Open question (F5 file): none

## Grounding

Tag: PARTIAL. The stamping pattern exists for assets (Run 13 FLT-16 snapshot as of occurred-at, `PackRecordSnapshots.cs:50-79`, allow-listed sources `PackManifestValidation.cs:51`); a person source is net-new and small.

- The prefill allow-list has no person source (F5-REF-60-1). The value must come from the status history (REF-59), not the live row, whenever occurred-at is earlier than entry (offline, REF-72).
- RR5 makes transactions and cylinder events pack-OWN tables, so a stamp for them needs columns, and a pack record needs fields (F5-REF-60-2): the two paths must call ONE stamper (never forked).
- Fleet reads qualification status at signing and audits an override (`QualificationGate.CheckSigningAsync`) but writes no stamp (F5-REF-60-3): the stamp is net-new.

Design (spec 2.6, the binding contract):
- `IPerformerQualificationStamper.StampAsync(request)` returns a canonical JSON stamp (name, each certification's type, number, program, status, effective and expiry dates, role, flags, as-at date, basis) and warnings; never blocks; throws only for a performer id that is not in the caller's organization.
- As-at date is the site-local date of occurred-at; the status is the latest history row on or before it; a row effective 1 June applies from the start of 1 June (Q-R6-1).
- Pack records: prefill source `performer.qualification:all` fills `performer_cert`; fields `performer`, `performer_cert`, `supervisor`, `supervisor_cert` (kind `stamp`, immutable). Pack-own tables: columns `performer_user_id`, `performer_name`, `performer_cert`, `supervisor_user_id`, `supervisor_cert`, `stamp_flags`, immutable, supplied by R2 (spec section 13).
- The Developer may build the minimal stub in R2 (same interface and JSON shape, `basis: current`, flags `no_certification`, `apprentice_no_supervisor`, `performer_external`, `stamp_basis_current`) and complete it in R6; stamps already written are never rewritten.
- A correction of the performer on a closed record is an addendum with a reason that writes a new stamp beside the original (`records.performerstamp.restamped`); a direct change to a stamp field is 422 `stamp_derived`.

## Design

- Stamp flags (closed list, stored on the record for REF-68): `no_certification`, `certification_suspended`, `certification_revoked`, `certification_expired`, `type_mismatch`, `apprentice_no_supervisor`, `supervisor_not_certified`, `supervisor_is_performer`, `performer_external`, `stamp_unavailable`, `stamp_basis_current`.
- Save responses carry `stampWarnings[]`; the form shows a non-blocking banner and read-only stamp chips.
- `GET /users/{id}/certification-as-at?on=&siteId=` (`qualifications.view`) returns what a stamp would say for a date; no write, no audit row.
- The stamp JSON never contains a field the viewer could not already see on the record; certificate numbers appear only in stamps and in the person's own record.
- Audit: the record's own `created` event carries `performer_cert`, `supervisor_cert`, `stamp_flags`; one new event for restamp. RS: stamping reads the performer under RLS; a foreign user id is 404.
- Retention: the stamp is part of the record and follows the record's policy (REF-64).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): an inspector asks "who did this and what card did they hold that day", not "what do they hold now"; the stamp must answer the first question even years later [INF].
- Technician lens: if a late entry typed after a suspension shows the person as suspended for work done before it, nobody will use the late-entry button [INF, U].

## Acceptance

### REF-60-AC1: revoked on 1 June, the April inspection still shows the active record (source acceptance)
- **Given** Dana Whitfield's Type II active since 2025-02-03 (number T2-00417), a leak inspection record saved on 2027-04-12 with performer Dana, and Dana's Type II revoked effective 2027-06-01
- **When** the April inspection is opened on 2027-06-02 and a second inspection with occurred-at 2027-06-01 is saved on 2027-06-02
- **Then** the April record's `performer_cert` still reads Type II, number T2-00417, status active, as-at 2027-04-12, no flags; the 1 June record reads status revoked, flag `certification_revoked`, and is saved

### REF-60-AC2: renumbering does not change old records
- **Given** Dana's Type II number T2-00417 and a transaction posted on 2027-03-15 stamped with it
- **When** Hannah changes the certificate number to T2-00999 on 2027-04-20 and Dana posts a new transaction on 2027-04-21
- **Then** the March transaction still shows T2-00417 and the April one shows T2-00999; the history has an `updated` row effective 2027-04-20 carrying the new number

### REF-60-AC3: late and offline entries read the history as at occurred-at
- **Given** Dana's Type II revoked effective 2027-06-01 and a transaction with occurred-at 2027-05-10 entered on 2027-06-04 with a late reason
- **When** the transaction is saved
- **Then** its stamp is as-at 2027-05-10 with status active and no certification flag, `stamp.basis` is `history`, and `GET /users/{Dana}/certification-as-at?on=2027-05-10` returns the same status

### REF-60-AC4: the stamp cannot be edited, a correction is an addendum with a restamp
- **Given** a closed leak inspection with performer Dana and stamp S1
- **When** a user tries a direct addendum on `performer_cert`, tries a SQL update of the stamp, and then Hannah (a person) adds an addendum changing `performer` to Priya Raman with reason "Entered under the wrong technician"
- **Then** the direct addendum is 422 `stamp_derived`, the SQL update is refused by the immutability trigger, and the third change stores a new stamp for Priya as-at the original occurred-at beside S1, S1 stays visible, and `records.performerstamp.restamped` is written

### REF-60-AC5: unknown performer, another organization and negative control (negative, cross-org)
- **Given** Alpha and Bravo, a Bravo user Zoe Marchetti, and a random uuid
- **When** an Alpha user creates a record naming Zoe as performer, and another naming the random uuid
- **Then** both get 404 with the same body and nothing is saved; negative control NC1 (naming Dana, 200) and NC2 (an external performer for a contractor record: saved with role `external`, flag `performer_external`)

### REF-60-AC6: replay, audit and the shared path for pack-own tables
- **Given** a refrigerant transaction posted with operation id OP-9 by Dana, and a failing audit writer in a second run
- **When** the post is sent five times with OP-9, and then once with the failing audit writer
- **Then** one transaction row exists carrying one stamp (`performer_cert` in the pack-own columns, produced by the same stamper as a pack record would use), the replays return the stored row, and the failing writer leaves no row and no stamp; a stamper failure (history unreadable) still saves the record with flag `stamp_unavailable`

## Deferred

Stamping records written before R6 (they keep `stamp_basis_current`); the data-quality list of stamp flags (REF-68, R7); the offline queue half (REF-72, R7) which calls the same posting service.
