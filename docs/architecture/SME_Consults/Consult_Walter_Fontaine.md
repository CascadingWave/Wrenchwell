# Consult: Walter Fontaine (AI SME persona, audit/retention/records lens) on Run 1 S1 architecture

> **Run 19 pointer (2026-12-10):** advice record from Run 1, kept as written. Re-read in Run 19: the advice stands; note that the export manifest is not frozen after completion as built (RF19-4, RS19-3 in run19-drift-record.md). Current set: [README](../README.md).
Not a human expert; no legal or compliance sign-off. Applicability of any rule to a customer is for their counsel. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.
Read: persona file, SME prompt, H-platform (PLT-15..24, 41, 46, 47, 53), D1-D12 (D6, D10, D12), decision register (D10, DG4, DI4), Run1 scope s2/s6/s7, 21cfr11 mapping, WOM-49/51 text, AST-16, MOB-18. Reg citations below come only from the Part 11 mapping and the persona's regulation list; I did not re-read the source regulation texts for 1910.146, 396.x, 117, 82 [V via mapping/WOM-49 text only].

**Verdict: Approve with changes.** The requirements are right; the data model needs the items below before it is frozen.

## 1. Audit service (PLT-22)
**Row contents** [SME, anchored to PLT-22 and 11.10(e) via mapping [V]]:
- audit_id (UUIDv7), org_id (and site_id where applicable), sequence number per org (gap detection).
- actor: user_id, actor_type (user, service account, system job, operator, AI), display name and role snapshot at the time (a name can change; the row must still say who).
- occurred_at_server (UTC, set by DB/server, never by the client); occurred_at_device (nullable, as claimed) plus device_id, offset/zone; synced_at.
- action (create, update, status change, sign, export, delete-attempt-denied, login, permission change, legal hold set/released, purge); entity_type, entity_id, field name.
- old_value, new_value (typed, field-level; redact secrets and file bytes, store file hash instead).
- reason (required text/code where the requirement demands one: correction, out of service, hold, purge, role change).
- request_id / correlation_id, client_op_id (the offline idempotency key), session_id, IP/user agent, source (UI, API, import job id, migration).
- Reserved provenance for AI (columns now, null in S1): origin (human/AI-suggested/AI-drafted), model_id/version, prompt or suggestion ref, approving_user_id, approved_at. Imani will want these; adding them later means rewriting an append-only table.
- Signature events (WOM-51, 11.50/11.70 [V via mapping]): signer name, time, meaning, record version hash.
**Tamper evidence:** a hash chain per org (row_hash = H(prev_hash || canonical row)) is cheap to write if serialized per org via a single audit writer or per-org advisory lock; the cost is write contention and verify tooling. [SME] Do it in S1 but minimal: store prev_hash/row_hash, ship a verify command, and anchor a daily chain head in a separate table or export. Do not build external notarization. If Priya vetoes per-row contention, fallback is hash per batch/per day with head sealed; per-row hashing is preferable because it proves "no quiet deletion" from a middle row.
**DB enforcement:** app role has INSERT and SELECT only on audit tables (REVOKE UPDATE, DELETE, TRUNCATE); table owner is a separate migration role the app never uses; add a trigger raising on UPDATE/DELETE as defense in depth; RLS on org_id for read. Definition of done "an audit row cannot be changed by the application" needs a test that connects as the app role and fails to update, delete, truncate, and drop. Partitioning by month is fine; retention of audit rows is by detach and archive, never by app delete.
**Org deletion/offboarding:** audit rows outlive the entity they describe and are retained at least as long as the record (11.10(e) [V via mapping]). There is no tenant "delete" in S1: offboard = export (PLT-47, PLT-41, includes audit) then keep or purge by contract and retention; purge is itself an audit event written to a platform-level ledger that survives the tenant (operator-scope, no tenant content).

## 2. Retention engine (PLT-23, WOM-49, D10)
- Model: retention_rule(record_type, period value + unit, trigger event [closed, canceled, vehicle left control, created], source citation, effective_from/to, version, org override). Rules are versioned data (PLT-37); a change creates a new version, never edits one. Each record stores the rule version it was evaluated under or the engine computes retain_until at close and stores it, so a later shorter rule cannot retroactively release records. Longest applicable rule wins (D10).
- Legal hold: hold(id, org, scope [record, asset, record type + date range, user], reason, placed_by, placed_at, released_by, released_at, release reason). Hold beats expiry; releasing needs a permission and a reason; both audited. Holds on deactivated users and retired assets must work.
- "No user delete inside retention": no delete route exists for retained types; a delete attempt returns a refusal and writes a denied-delete audit row. Enforce in the service layer and in DB (a trigger/policy on retained tables), not only the UI. Outside retention, a user still gets "archive", not delete, unless customer policy says otherwise.
- "Default after expiry is keep" (D10a): the engine only marks records "eligible for purge"; nothing runs unless a customer policy exists, is approved by a named role, and is previewed (counts, dry run). Purge writes a purge record (what, count, rule version, policy, who approved, time, hash of manifest) and is never silent.
- Retention starts at a trigger, not creation (e.g. 1 year after permit canceled; vehicle records after leaving control [V via WOM-49 text]). S1 must have the trigger concept even though no trigger records exist yet.
**S1 record types needing a retention entry** (so the engine is complete when S2+ arrives): audit rows (>= life of the record they describe), users and role assignments, qualification records, assets and status history, locations, asset documents and their revisions, meter readings, import batches and error reports, labels/QR issuance, API keys and service account events, notifications delivery log, legal holds, purge records, exports (the export manifest). Pack-defined defaults (permit 1 yr, DVIR 3 mo, periodic inspection 14 mo, 1 yr + 6 mo vehicle, food 2 yr, refrigerant 3 yr [V via WOM-49 text]) are seeded as pack data, S2+. [U] I have not independently checked those periods against current regulation text this session.

## 3. Export with audit (PLT-24, PLT-41)
Contents: record fields (current values, readable labels and machine keys), full audit trail for the record and its children, signatures with name/time/meaning and the record version signed, attached files with SHA-256 and revision history, retention status (rule, retain_until, holds), status/addenda history, export manifest (who exported, when, scope, schema version, row counts, hashes), audit chain verification result. Formats: PDF (readable) and CSV/JSON (electronic) with documented schema. The export itself is audited; org_id isolation is tested; permission "export" required (PLT-16). Per-tenant full export must include audit data and restore into an empty environment (PLT-46).

## 4. Users, qualification, roles
- PLT-15: user rows never deleted; deactivation keeps the name, ID and history resolvable; a deactivated user cannot sign in, but audit and signatures still show them. Reactivation audited. Email reuse by someone else must not re-point history (key on user_id).
- PLT-18 (D6 [V]): qualification record = type, number/evidence, expiry, plus issuer, verified_by; history of edits, expiry computed, never auto-deleted. Warning only at assignment (D6), but warnings shown must be logged if overridden later.
- PLT-16: permission per action and site; role assignment history with effective dates (who held which role when - an auditor asks "was he allowed then?"). No self-grant: a user cannot grant themselves a role or approve their own role change; the last administrator cannot be removed.
- Separation of duty (persona rule): the sign and approve permissions are separate from edit; platform-level rule "creator of a change cannot approve it" configurable by permission; operator console has no tenant-data access by default (PLT-43).

## 5. Asset retire, never delete (AST-16)
No delete endpoint. Retire sets status, effective date, reason, user; PMs suspended (not deleted); history, documents, meters and children remain readable and exportable; retired assets stay in search with a filter. Child assets and open items: block retire with open work (S2) or require explicit disposition. Reactivation is a status change with a reason, audited. Tag reuse: a retired asset's tag cannot silently be reassigned (system ID is permanent, AST-05).

## 6. Time
Server UTC time is the record of truth, and the client time is evidence. Store both; show both when they differ by more than a tolerance (say 5 min). Offline-ready: sync stamps synced_at; late-synced rows keep device occurred_at. Never let a client set the server time or backdate a closed record. Future-dated device clock gets flagged. Site time zone for display only (PLT-39). Signature time = server time at accept.

## 7. Top 10 exceptions I insist on
1. App role attempts UPDATE/DELETE/TRUNCATE on audit: refused at DB, and the attempt is logged separately.
2. Audit write fails: the business transaction rolls back (audit in same transaction) - no unaudited change.
3. User deactivated mid-session or mid-signature: session killed, later write refused, prior history intact.
4. Legal hold placed after expiry but before purge: purge blocked.
5. Rule version shortened after records were stamped: existing retain_until does not shrink.
6. Retained record deletion via API, bulk import "replace", or cascade from a parent asset/location: all refused.
7. Device clock wrong by days: both timestamps stored, flag shown, server order authoritative.
8. Same offline write retried (client_op_id): one record, one audit row.
9. Tenant offboarding with a hold or unexpired records: export delivered, purge refuses the held/unexpired.
10. Admin removes own admin role or last admin / user grants self a role: blocked. Plus: CSV import overwriting existing assets (AST-08) writes field-level audit with the import batch id.

## 7b. Given/When/Then
**PLT-22:** Given a record edited by user A, When the change commits, Then one audit row exists with actor, server time, device time, field, old and new values, reason (if required), request id and org_id, and chain hash. Given the app DB role, When it issues UPDATE or DELETE on the audit table, Then the DB refuses and a denied-attempt event is recorded elsewhere. Given the audit write fails, When the user saves, Then the save is rolled back.
**PLT-23:** Given a record type with 1-year retention and a closed record, When a user (any role) requests delete, Then it is refused, audited, and the record remains. Given a hold on the record, When retention expires, Then no purge is offered. Given retention expired and no purge policy, Then the record is retained and shown "eligible, kept". Given a rule changed from 3 to 1 year, Then previously stamped records keep their longer retain_until.
**PLT-24:** Given a record with edits and a signature, When an authorized user exports it, Then PDF and CSV/JSON contain fields, full audit trail, signature (name, time, meaning), file hashes and a manifest; Given a user without export permission or from another tenant, Then it is refused and the attempt logged.
**AST-16:** Given an asset with history, When an admin retires it with a reason, Then status is retired, PMs suspended, all history and documents remain visible and exportable, and no delete action exists; When anyone calls delete via API, Then refused and logged.

## 8. Disagreements I expect from Priya Nair
- **Hash chaining cost:** she will want it deferred or batched (write serialization, verify complexity). My position: per-org chain in S1 with a verify command; accept batch-sealed hashing only if the writer is a single queue. Orchestrator rules.
- **Audit in same DB vs separate:** Priya likely prefers a separate store/role for blast-radius and scale; I accept a separate schema with separate owner role in the same Postgres for S1 (transactional atomicity matters more than physical separation) if the DB owner is not the app and backups are verified, with a path to ship a copy elsewhere. The "same DB cannot be tampered with by a DBA" gap should be stated, not hidden.
- **Retention vs storage cost / right-to-erase:** she may want purge by default; I hold D10a default-keep. Personal-data erasure requests: [U] a counsel question; propose pseudonymize display fields while keeping the user_id.
- **RLS on audit reads and operator access:** she may want the operator to see audit for support; I say no tenant data by default (PLT-43).
- **Field-level old/new values may hold sensitive data (PLT-21):** she will want redaction; agreed for secrets, but never redact business values.
