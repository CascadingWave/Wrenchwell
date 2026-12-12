# Audit trail and hash chain

Every module records significant changes and security events through one append-only audit service (PLT-22). The
audit row is written in the same database transaction as the change it describes, so a change cannot commit without
its audit record (decision D14).

## What is recorded

Each event records the organization, a per-organization sequence number, when it happened, the actor (user, system job
or operator-triggered system actor), the roles the user held at the time, the source address, the request id, the
action, the record affected, old and new values and a reason where one is required
(`backend/src/Wrenchwell.Modules.Audit/AuditWriter.cs`). Security events include failed sign-ins, lockouts, MFA
failures, recovery code use, access denied (403/404 by a signed-in user), badge issue, revoke and sign-in.

Secrets are not written: members whose names contain `password`, `secret`, `token`, `pin`, `verifier`, `key_hash` or
`recovery` are replaced with `[redacted]` before the row is stored (`AuditWriter.cs` `ToJson`; test
`backend/tests/Wrenchwell.Tests.Unit/AuditRedactionTests.cs`).

## Append-only in the database

| Control | Where |
|---|---|
| `ww_app` holds only SELECT and INSERT on `audit.audit_event`, and nothing on its partitions | `backend/src/Wrenchwell.Data/Migrations/Sql/M005_Audit.generated.sql`, `M005_Audit.controls.sql`; guard G6 in `backend/tests/Wrenchwell.Tests.Integration/Isolation/CatalogGuardTests.cs` |
| A row trigger refuses any UPDATE or DELETE with error **WW001**; a statement trigger refuses TRUNCATE with WW001 | `platform.tg_reject_update_delete`, `platform.tg_reject_truncate` in `M001_Foundations.sql`; triggers in `M005_Audit.generated.sql` |
| The table owner `ww_owner` cannot insert (`WITH CHECK (false)`) and, with an organization in context, its UPDATE or DELETE reaches the trigger and fails with WW001 (fix forward for QA finding NC-6, decision D29) | `M013_AuditOwnerGuard.sql` |
| Row-level security forced on the parent and every monthly partition; a default partition catches out-of-range rows | `M005_Audit.controls.sql` (`audit.secure_partition`, `audit.ensure_partitions`), `M013_AuditOwnerGuard.sql` |
| Daily seals (`audit.audit_chain_seal`) are also insert-only (same triggers, SELECT and INSERT only for `ww_app`) | `M005_Audit.generated.sql` |
| No update or delete path to audit rows exists in application code; the query service is read-only | `backend/src/Wrenchwell.Modules.Audit/AuditServices.cs` (`AuditQueryService`) |

Tests: NC-6 in `backend/tests/Wrenchwell.Tests.Integration/Isolation/RowLevelSecurityTests.cs` proves that `ww_app`
cannot UPDATE, DELETE or TRUNCATE the trail or touch a partition directly, and that the owner meets WW001 even with
forced RLS lifted.

## Hash chain

- **Per organization.** Each organization has its own chain with a head row (`audit.audit_chain_head`) holding the
  last sequence number and hash.
- **Hash.** `row_hash = SHA-256(prev_hash || canonical JSON of the row without the two hash columns)`. The canonical
  form is RFC 8785 (JSON Canonicalization Scheme: members sorted, no whitespace, minimal escaping, shortest number
  form), so the hash can be recomputed from stored rows (`backend/src/Wrenchwell.Modules.Audit/CanonicalJson.cs`,
  `AuditWriter.cs`; tests `backend/tests/Wrenchwell.Tests.Unit/CanonicalJsonTests.cs`).
- **Gate at insert.** The writer locks the chain head (`FOR UPDATE`). A BEFORE INSERT trigger
  (`audit.tg_audit_chain_check`, `M001_Foundations.sql`) refuses any event whose sequence is not the head plus one or
  whose previous hash is not the head's hash, then advances the head.
- **Daily seals.** Each closed business day (in the organization's time zone) with events gets a seal recording the
  first and last sequence and the head hash (`AuditServices.cs` `AuditChainService.SealAsync`). A day that is still open
  is never sealed, and a day that already has a seal is skipped: seals are never changed (Run 2 L-DD1; tests
  `Run2/AuditSealingTests.cs`). Late events of such a day go into the next closed day's seal, so the seal ranges stay
  contiguous; verification reports a break when any event is covered by no seal (CSE-R2-04).
- **Verification.** The verify job recomputes every row hash from sequence 1, checks the links, checks for sequence
  gaps and checks each seal's head hash; it records the result and names the first bad position
  (`AuditChainService.VerifyAsync`). "Verify chain now" first seals the closed days and anchors its row on the latest
  seal; before an organization's first business day has closed it recomputes and answers but writes no row (the row
  needs a seal), and a break found then is recorded by the failed nightly job (L-DD1). The Worker runs seal and verify every night per organization; a break marks the
  job failed and logs an error with the organization id and sequence
  (`backend/src/Wrenchwell.Hosting/OrganizationJobs.cs`). Tests:
  `backend/tests/Wrenchwell.Tests.Integration/Audit/AuditChainTests.cs`.

## Known limit: a database administrator (decision D41)

The chain detects tampering; it cannot prevent a PostgreSQL superuser (or anyone who can lift the controls above) from
changing the database. For example, raising `audit_chain_head.last_seq` directly is not refused at write time; the next
write continues from the new head and the resulting gap is reported by verification ("Sequence gap") and by the
nightly job. A superuser who rewrites every row and seal consistently would not be detected by in-database verification
alone. The Technical Architecture names further anchors outside the database (seal heads in backup and export
manifests, an optional seal digest email); those are **not implemented in S1**.

Licensee measures: restrict the superuser and `ww_owner` credentials, keep backups (which carry the seals) separately,
and review the nightly job status.
