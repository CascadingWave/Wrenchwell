---
id: REF-11
title: "Service by someone other than the owner: contractor record, documentation, late receipt"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-11; grounding G2 (REF-11)"
tag: PARTIAL
decisions: ["RR5", "RR27", "RR28", "Run 13 FL (late entry, M215 pattern)"]
owner-overlap: "REF-09 (transaction record, R1), REF-14 (corrections, this round), REF-30/REF-31 (clock start from the occurred-at date, R3), REF-59 to REF-63 (owner's own technician stamps, R6), REF-66 (appliance packet shows the late receipt, R6), REF-68 (data-quality 'documentation pending', R7), MOB-10 (late entry)"
screens: ["Add refrigerant (contractor block)", "Transaction detail (documentation history)", "Appliance service log (chips)"]
components: ["refrigerant_transaction (source = contractor, contractor_company, performed_by_name, R1 late_entry and late_reason)", "refrigerant_transaction_addendum", "POST /refrigerant/transactions/{id}/documentation", "ContractorDocumentationService", "worker job refrigerant.contractor_documentation_reminder", "pack setting refrigerant.contractor_documentation_days"]
---

# REF-11 - Service by someone other than the owner: contractor record, documentation, late receipt

## Requirement

A contractor-supplied service record is entered with: company; technician name; certification type and number as stated on the document; the documentation attached; the date the documentation was received. The record carries the fields in REF-09 and cannot be marked complete without them. The date of the service is the occurred-at date, not the receipt date; a late receipt shows as a late entry (MOB-10). An admin-set reminder fires when a contractor work order is closed with no documentation after N days.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(b), (l)(4); S82 82.157(b), (l)(2); S82 82.166(j); MOB-10; SME:CL

Open question (F5 file): Does a late-delivered record change the start of a clock? (Q4)

## Grounding

Tag: PARTIAL. The late-entry pattern is built three ways (work order status events `late_entry` + `late_reason` with the CHECK of M030:188; pre-use M209; pack record occurrence M215 `PackRecordService.cs:200,209`); the contractor identity and documentation have no home today (certification records are for the owner's own staff); there is no reminder rule (rules may not act on pack records, FL23).

- The new pack-own transaction table (RR5) copies the late columns and the CHECK `(NOT late_entry OR late_reason IS NOT NULL)`; the flag is computed by a BEFORE INSERT trigger from the DB clock and the margin in force (stored on the row so the flag is reproducible).
- Q4 is answered by the engine already: a calculation event starts a clock at the run's occurred time and `ClockEventStarter` earliest-wins (`ClockEventStarter.cs:247-249`, `CorrectFromEventAsync`) corrects an open clock when an earlier event is recorded late. The pack decision is the clock template `repeat_policy` (R3). The product never moves a start date silently.
- Documentation after posting must not update the transaction (append-only, RR5): an addendum table carries it; the "complete" state is derived.
- Reminder primitives: notification types handler (`PackNotificationTypes.cs:16`), `AudienceNotifier` with a dedupe key (`AudienceNotifier.cs:30-38`), the daily organization job pattern.

F5 findings: F5-REF-11-1 (no new mechanism for the late flag beyond copying the pack-record columns); F5-REF-11-2 (Q4 answered by earliest-wins). Reconciliation: R1's REF-09 "person performing" field is the owner's staff; for a contractor row `contractor_technician_name` is that person.

## Design

- Columns on `refrigerant_transaction`: R1 supplies `source` (`contractor` marks the row), `performed_by_name` (the technician), `late_entry` and `late_reason`; R2 (M232) adds `contractor_company` (required by CHECK when `source = contractor`). The occurred-at date is the service date; `recorded_at` is the DB clock.
- Table `refrigerant_transaction_addendum` (M233, append-only): kind `contractor_documentation` with company, technician name, certification type and number as stated, `document_id` (document register), `received_on`; all six required by CHECK for that kind; a corrected documentation is a new row with `supersedes_id`. `documentation_complete` is derived from the head row.
- A contractor row can be saved with the company and technician only (recording is never blocked); it shows "documentation pending" until the head addendum is complete and is never shown as complete before.
- `POST /refrigerant/transactions/{id}/documentation`, `refrigerant.create` at the site, replay-safe by `Idempotency-Key`; audit `refrigerant.transaction.documented`.
- Reminder: pack setting `refrigerant.contractor_documentation_days` (int, admin, 0 = off); daily organization job finds contractor rows whose linked work order closed more than N site-local days ago with no head addendum and sends the notification type `refrigerant_contractor_documentation_overdue` once per row (dedupe key `refrigerant.contractor_doc:<transaction id>`); audit `refrigerant.contractor.reminded`. The job never changes a record; rules and AI do not create it.
- Late: the screen asks for a late reason when `recorded_at - occurred_at` exceeds the margin (the margin is the pack setting `refrigerant.late_margin_minutes`); the late chip and the receipt date show on the service log, the detail and (R6) the appliance packet.
- Roles: technician baseline posts; documentation by `refrigerant.create`; the reminder audience is the site's refrigerant administrators. Isolation: addendum rows resolve under RLS and the site scope; a foreign document id is 404.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the paper trail is the evidence; the date of the work is the work date, and a late receipt must be visible, never hidden [INF].
- Walter Fontaine [SME]: wants the late receipt visible in the packet, not just flagged; the addendum history gives that (R6 reads it) [INF].
- Anil Raman [SME]: occurred-at versus recorded-at must both exist on the row; the receipt date is a third date and must not replace either [INF].

## Acceptance

### REF-11-AC1: contractor adds refrigerant 1 March, paper arrives 20 March (source acceptance)
- **Given** organization Alpha, site Depot North, appliance WALKIN-3 circuit 1, `refrigerant.late_margin_minutes` 60 (the R1 default), Dana Okafor (technician, `refrigerant.create` at Depot North)
- **When** on 2027-03-20 Dana posts an addition of 6.0000 lb R-404A with `source` contractor, `contractorCompany` "Northwind Refrigeration", `performedByName` "Eli Vance", `occurredAt` 2027-03-01 09:00 site-local, `lateReason` "Contractor paper arrived 20 March", and then records the documentation (certification type "Type II", number "123456", attached document, `receivedOn` 2027-03-20)
- **Then** the transaction `service_date` is 2027-03-01, `late_entry` is true with the reason, `recorded_at` is the database time of 2027-03-20, the documentation addendum is the head row and the row shows documentation complete; a clock started by this addition starts on 2027-03-01 (R3 reads `occurred_at`)

### REF-11-AC2: cannot be marked complete without the six fields
- **Given** the same contractor row with only company and technician name
- **When** Dana posts a documentation addendum without a `receivedOn` and then one with all six fields
- **Then** the first is 422 naming `receivedOn`, no row is written; after the second the head row is complete; before it the service log shows "documentation pending" and never "complete"

### REF-11-AC3: a late entry needs a reason; a contractor row needs its identity (negative)
- **Given** the late margin 60 minutes and a back-dated entry of 20 days
- **When** Dana posts with no `lateReason`, and posts a contractor row with no technician name
- **Then** the first is 422 `occurrence_late_reason_required` (R1), the second is 422 on `performedByName`; no row is written for either, and a direct SQL insert that sets `late_entry` true with no reason is refused by the CHECK

### REF-11-AC4: reminder fires once after N days (admin-set)
- **Given** `refrigerant.contractor_documentation_days` 14 at Depot North, a contractor row whose work order closed on 2027-03-01 with no documentation, and Leo Marchetti (administrator) as audience
- **When** the daily job runs on 2027-03-14, 2027-03-15 and 2027-03-16, and Dana records the documentation on 2027-03-17
- **Then** exactly one notification `refrigerant_contractor_documentation_overdue` is sent (on the first run on or after 2027-03-15, dedupe key `refrigerant.contractor_doc:<id>`), one `refrigerant.contractor.reminded` row exists, and no notification is sent after the documentation exists; with the setting 0 nothing is sent

### REF-11-AC5: replay and concurrency
- **Given** a contractor row and the documentation request with `Idempotency-Key` K1
- **When** the request is sent five times, and separately two supervisors send a corrected documentation with the same `supersedesId` at the same time
- **Then** the five sends write one addendum row and one `refrigerant.transaction.documented` row (the repeats answer 200 with the same row); of the two concurrent corrections one succeeds and the other is 409, and both earlier rows stay visible

### REF-11-AC6: isolation with negative controls
- **Given** the contractor row at Alpha Depot North, Tess Whitfield (administrator of organization Bravo), and Omar Haddad (Alpha, `refrigerant.create` only at Depot South)
- **When** each calls `POST /refrigerant/transactions/{id}/documentation` and `GET /refrigerant/transactions/{id}` for the row, and Dana sends a Bravo document id as `documentId`
- **Then** Tess and Omar get 404 with the same body as an unknown id, the Bravo document id is 404, no row is written; negative controls NC1 (Dana reads, 200) and NC2 (Dana documents, 201)

### REF-11-AC7: own-service rows and non-person actors (negative)
- **Given** an own-service row and an import-source actor
- **When** documentation is posted for the own-service row, and the import actor posts documentation
- **Then** the first is 422 `not_a_contractor_row`; the second is 403 `regulated_action_person_only` with one audited refusal row; nothing is written

## Deferred

The technician certification stamp for the owner's own staff is R6 (REF-59 to REF-63). The data-quality dashboard item for "documentation pending" is R7 (REF-68; R2 supplies the derived state). Whether a late record changes a clock start is the R3 template `repeat_policy`; R2 only supplies the occurred-at date.
