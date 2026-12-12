# Runbook: incidents

**Applies to:** installed and hosted editions. **Who:** the installation's IT administrator, with the organization
administrators and CascadingWave as named below. **Walk record:** [walk-records.md](walk-records.md).

This runbook does not give legal advice. Whether an incident must be reported to a regulator, a customer or the
people affected is a decision for the licensee's counsel; the steps below preserve the facts they will need.

## 1. Detection

Watch these signals:

| Signal | Where |
|---|---|
| Application down or slow | `GET /healthz` on the API (`backend/src/Wrenchwell.Api/Program.cs`) and on the static server; container status |
| Background job failures | operator console, job monitor (`backend/src/Wrenchwell.Modules.Operations/JobMonitor.cs`) |
| Audit chain verification failed | Audit trail, Seals and verification, in each organization; `reporting.v_audit_chain_health` (`last_verification_result`, `break_seq`) |
| Repeated failed sign-ins, lockouts, permission denials | Audit trail, Security events report and its CSV export (`POST /api/v1/audit/security/export`); lockout alerts to administrators (PLT-13) |
| Unexpected outbound network connections | host firewall logs; Wrenchwell makes no outbound call that the licensee has not configured ([egress](../security/egress.md)) |
| A user reports seeing another organization's data | support channel; treat as Section 5 at once |
| Errors in logs | API and worker logs (structured; they contain no passwords, tokens or personal data by rule) |

## 2. Triage

1. Open an incident record: time detected (with time zone), who detected it, what was seen, which organizations.
2. Classify:
   - **Tier 1 candidate** if it touches any of: one organization seeing or changing another's data; a regulated record
     (inspection record, permit, certification, signature, audit trail, retention) altered, back-dated, deleted or
     left unsigned; a legal hard stop weakened; a compliance figure computed differently from its displayed
     definition; AI output reaching a regulated record without a person. (These are the domain amplification
     criteria in `docs/podium/domain-rules.md`.) Follow sections 4 and 5 as they apply, and notify CascadingWave the
     same day.
   - **Ordinary** otherwise: fix, record, and review at the next maintenance window.
3. Preserve evidence before changing anything: take a backup ([restore.md](restore.md)) and copy the logs of the
   affected period. Do not restart containers before the logs are copied.
4. Never delete records, audit rows or log files to contain an incident.

## 3. Common incidents

| Symptom | First steps |
|---|---|
| API down | check the database is reachable and the secret files are readable; check free disk; restart the API container; check `/healthz` |
| Mail not delivered | operator console job monitor, notifications outbox; check the licensee mail server settings (PLT-27); nothing is lost, the outbox retries |
| Account locked out, administrator unavailable | `Wrenchwell.Tools break-glass-unlock --org <code> --email <e> --reason <text>` (writes an audit event; PLT-13) |
| Suspected stolen password | administrator deactivates the user or resets MFA; sessions end; review the security events report |
| Lost Data Protection keys | restore the key folder from the latest backup; without it, encrypted notification bodies cannot be read and users must sign in again |

## 4. Audit chain break

The audit trail of each organization is a hash chain: each event carries the hash of the previous one, daily seals
record the chain head, and verification recomputes it (`backend/src/Wrenchwell.Modules.Audit/`). The application role
cannot change audit rows at all (`UPDATE`, `DELETE` and `TRUNCATE` are refused); only someone with database superuser
or owner access, outside the application, could. A break therefore means **the database was changed outside the
application, or the storage is damaged**. Treat it as a Tier 1 candidate.

1. Record the verification result: organization, `break_seq` (the first sequence number that does not verify), the
   last good seal date. (Screen: Seals and verification; view `reporting.v_audit_chain_health`.)
2. Do not try to "repair" the chain. There is no repair function by design.
3. Restrict database access: list who holds superuser, `ww_owner` and host access; rotate the database role password
   files (`Wrenchwell.Tools bootstrap` re-applies passwords from the files) and the superuser password.
4. Take a backup of the current state (evidence), labelled as such.
5. Compare with the last backup taken before the last good seal: restore it into a separate, clean database
   ([restore.md](restore.md)) and compare the audit events from `break_seq` onward. The differences show what was
   changed.
6. A sequence gap (a missing number) is reported as "Sequence gap" by verification: it means events were removed or
   the chain head was raised directly (decision D41). Same steps.
7. Tell the affected organization's administrators: which period is affected and that the evidence is preserved.
8. Notify CascadingWave with the verification output and the comparison.

## 5. Suspected cross-organization exposure (Tier 1)

Wrenchwell isolates organizations in the database itself: every organization's rows carry `org_id`, row-level security
is forced on every tenant table, and a request with no organization context sees no rows
(`docs/security/tenancy-and-isolation.md`). A report that one organization saw or changed another's data is still
taken as true until disproved.

1. **Contain within the hour.** If the report names a specific screen or export, ask the operator console to suspend
   the affected organizations' access only if the exposure is ongoing (operator console, organization, Suspend, with a
   reason; this ends sessions). Do not take the whole installation down unless the exposure cannot be located.
2. **Preserve evidence:** backup, logs of the period, the reporter's screenshots, the exact time and user.
3. **Establish facts from the audit trail** of both organizations: who signed in, which records were viewed or
   exported (exports, security events, record views where audited), and from which session.
4. **Check the database controls are intact** (run as the superuser, read-only queries):
   - every tenant table still has row-level security enabled and forced (the build's structural guard checks the same
     thing: `relrowsecurity` and `relforcerowsecurity` on every table with `org_id`);
   - the roles: `ww_app` is not a superuser, does not own tables and has `NOBYPASSRLS`; no new role or grant exists.
5. **Check operator access:** the operator console cannot read tenant data by default (PLT-43); look for support access
   grants in the operator console (organization, Grants) for the period.
6. **Decide** with the Orchestrator (CascadingWave) and the licensee's counsel whether notification of the
   organizations or others is required. Wrenchwell provides the facts; it makes no reporting decision.
7. **Fix forward:** any code fix ships as a release with an isolation test that fails before the fix and passes after
   (the product's definition of done). Record the release in the incident record.
8. **Close** the incident with: timeline, root cause, data affected (organizations, record types, counts), fix,
   evidence locations, who was told and when.

## 6. After every incident

- Complete the incident record and keep it with the installation's records.
- If a runbook step was wrong or missing, correct the runbook and note it in [walk-records.md](walk-records.md).
