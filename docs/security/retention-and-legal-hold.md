# Retention and legal hold

Records are kept for their retention period, then kept by default until an approved purge removes them. Users and
assets are never deleted (they are deactivated or retired). Code: `backend/src/Wrenchwell.Modules.Retention/RetentionService.cs`
and the database guard in `backend/src/Wrenchwell.Data/Migrations/Sql/M001_Foundations.sql`.

## Retention periods are data, never invented

- Periods come only from **approved policy versions** (platform default, content pack default or an organization
  override), each with a version, a source citation and effective dates (`docs/podium/stack-rules.md` section 1, PLT-37).
- **No period is invented** (decision D32). A record type with no approved policy is never stamped and is kept; the
  delete guard refuses anything unstamped. Screens say "No policy set: records are kept".
- When a governed record is created or reaches its trigger event, it receives a **retention stamp** (`retain_until`)
  from the longest applicable approved policy. A stamp is set once and never shortened (`RetentionStamper`).

## No user delete inside retention

- There is no user delete action on a record inside its retention period (`docs/podium/domain-rules.md` rule 3).
- **Database delete guard.** Every retention-governed table that allows purging has a BEFORE DELETE trigger,
  `rules.tg_guard_retention_delete`, which refuses a delete (error **WW002**) unless all of the following hold:
  the record type is registered and purgeable; the transaction carries an `app.purge_record_id` that belongs to an
  **approved** purge policy for that record type; the record's stamp is "eligible, kept" and `retain_until` has passed;
  and no active legal hold covers the record, its asset, its user or its record type (`M001_Foundations.sql`).
- Tables whose rows are never deleted (for example users and assets) refuse DELETE with WW002
  (`platform.tg_reject_delete`); ledger tables refuse UPDATE and DELETE with WW001.
- The API maps WW002 to "This record is kept by the retention rules and cannot be removed" (409)
  (`backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs`).

## Default after expiry is keep

A nightly job (`backend/src/Wrenchwell.Hosting/OrganizationJobs.cs`, `RetentionService.RunEligibilityAsync`) moves
expired stamps to "eligible, kept" (or "held" when a legal hold covers them). Nothing is removed automatically.

## Legal hold

- A hold can cover one record, an asset, a user, or a range of a record type. While a hold is active, the delete guard
  refuses the delete regardless of retention.
- **Release is two-person.** The person who placed a hold cannot release it (decisions D33, D34, D46;
  `RetentionService.ReleaseHoldAsync`). Release requires a reason and is audited.
- Holds are per organization: one organization's hold does not affect another's
  (test `PLT23_AC8_...` in `backend/tests/Wrenchwell.Tests.Integration/Records/RetentionTests.cs`).

## Purge

1. An administrator creates a purge policy (draft) for a record type.
2. A **dry run** counts what would be purged and what a hold excludes; it changes nothing but the stored preview.
3. A **different person** approves it (always two-person; `RetentionService.ApproveAsync`).
4. Execution writes a purge record first, sets `app.purge_record_id` for the database guard, deletes only eligible,
   unheld records (children first), marks their stamps purged and audits the run (`RetentionService.ExecuteAsync`).
   For record type `work_request` (the spam path) the deletes go through `rules.purge_request_family(uuid[])` (M077,
   Run 7 CO-R7-15 I-1): `ww_app` holds no DELETE on the six request-family tables, and the definer function deletes the
   children and the request of the current organization only, with the same delete guard firing on every row.

Test: `PLT23_AC4_AC6_GivenPurgeWorkflow_WhenExecuted_ThenOnlyEligibleUnheldPurge...` and `PLT23_AC7_...` in
`RetentionTests.cs`.

## Organization overrides of a period

An organization's change to a retention period is first a **proposal** (an audit event and a configuration change
row) and becomes a policy only when approved. Approval by the proposer is always refused, whatever the organization's
`creator_cannot_approve` setting says (D84, R6f observation 7; this answers the D46 open question).

## Stored files, including qualification evidence (Run 2 C-03)

Stored files (`app.file_object`: documents, qualification evidence, export outputs) are never deleted by a user or by
the application: replacing a qualification's evidence file links the new file and keeps the old one, and removing it
clears the link only (`QualificationService`, tests `C03_AC5_*` in
`backend/tests/Wrenchwell.Tests.Integration/Run2/QualificationEvidenceTests.cs`). No retention period or purge is
defined for files in Run 2. Erasure of a deactivated person's evidence files is an open counsel item.

## Custody records (Run 2 AST-30 / INV-29, M028)

`app.custody_record` is retention-governed and never deleted. Its record type `custody_record` follows the asset
(`follows: asset`, purge not supported; `backend/src/Wrenchwell.Data/Seed/system-seed.json`), so a custody record is
kept for as long as its asset's record is kept. `ww_app` has no DELETE grant, and `platform.tg_reject_delete` (WW002) and
`tg_reject_truncate` stop a delete by any role, the owner included (`M028_Custody.sql`). A returned record is frozen by
`tg_custody_returned_freeze` (WW001); while it is open only the due date, the overdue bookkeeping and the check-in may
change (WW003). Mistakes are corrected by a new record or an audited check-in, never by deletion. Tests:
`GivenOwnRecord_WhenDeleted_*` and `GivenReturnedRecord_WhenAnyColumnIsUpdated_*` in
`backend/tests/Wrenchwell.Tests.Integration/Run2/CustodyRecordIsolationTests.cs`.

## Technical tables outside retention (Run 2)

`app.saml_assertion_seen` (M027) holds SAML request and assertion ids for replay protection only: no personal data, no
audit meaning, no record type and no retention class. It is the one Run 2 table where `ww_app` may DELETE (rows past
`expires_at`). Passkeys (`app.passkey`) are not deleted: removing a passkey keeps its row as history.

## Backups

Purged records remain in older backups until those backups age out (Technical Architecture, backup section). Backup
tooling is part of the packaging work and is **not part of the S1 code reviewed for this pack**; the licensee's backup
retention determines how long purged data persists there.

## Two-person retention approvals (R6f observation 7, decision D84)

Approving a retention override proposal is two-person always, like legal-hold release and purge approval: the
organization setting `creator_cannot_approve` no longer switches it off (`RetentionService.ApproveProposalAsync`; test
`R6f_Obs7_*`).

## Run 5: parts, inventory and purchasing

Run 5 adds records that are business evidence: the stock ledger (`stock_transaction`), reservations, transfers, part line
reviews, requisitions with their decisions, purchase orders with revisions and send records, receipts and receipt lines,
price history, and (R4) count sheets and lines and calibration records. None can be deleted by a user or by SQL (no DELETE
grant, reject triggers). A mistake is fixed by a reversal or a new record that names the one it corrects, never by an edit
or a delete. Parts, vendors and storerooms are retired, deactivated or closed, never deleted.

- **Registration as record types (K239, R4 contract; verify against code at Gate 4).** At the time of writing no Run 5 table
  is registered in `system-seed.json` `record_types`, so a legal hold cannot yet be placed on these records. The R4 contract
  registers every Run 5 table, all "never purged", with one exception: `stock_reservation`, purgeable 400 days after it is
  fulfilled or released (rule `inventory.retention` `reservation_days`), only through the retention engine.
- **Sealed calibration records** (R4 contract): once approved, a record is frozen by a trigger and is never purged.
- The Worker's reorder and sweep jobs write no deletes. See [run5-threat-model.md](run5-threat-model.md) section 11.
