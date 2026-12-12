---
id: CO-4
title: "Carry-over CSE-17 and CR-7: no recipient addresses in logs; claim-send-record for the new notice worker"
module: "Notifications and workers (PLT)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_C.md section 1b rows CSE-17 and CR-7/RF-A; Addendum Run 4 D13, D26; grounding_A.md section 2 (job host)"
parent: "CSE-17 and CR-7 (Run 3 Gate 4 review). Round R1 for the log fix and the pattern; the notice worker itself lands in R3."
decisions: ["Addendum D13", "Addendum D26", "Run 3 notification rulings"]
owner-overlap: "PMS-22 / PLN-10 reminder and expiry service (R3), ContactMailer and ContactMailSender (existing, retro-fix of the old pattern is deferred), INotifier"
screens: []
components: []
---

# CO-4 - No recipient addresses in logs; claim-send-record pattern

## Requirement

Two carried findings for the new Run 4 notice worker (PM due notices, expiry reminders, inspection and clock warnings, planner notices; Addendum D13). CSE-17: the SMTP reply text, which contains the recipient address, reaches the log (ContactMailer.cs line 34); the new worker must not copy that pattern. CR-7: contact mail is at-least-once and may resend with a new token because the hand-off marker has flaws; the new worker must use claim-send-record, with an idempotent record step. The retro-fix of the existing ContactMailSender is deferred [V grounding_C section 1b].

REUSE (confirmed paths): `INotifier.NotifyAsync(NotifyRequest)` with a `DedupeKey` and the outbox (`app.outbox_message`, OutboxDelivery) in `backend/src/Wrenchwell.Modules.Notifications`; the per-org job loop `backend/src/Wrenchwell.Hosting/OrganizationJobs.cs` with savepoints per item (as `WorkOrderOverdue.cs`); the existing small fix point `backend/src/Wrenchwell.Modules.Notifications/ContactMailer.cs` (the log line is fixed here because it is the pattern the new worker would otherwise copy). NET-NEW: the claim-send-record helper used by the R3 worker (claim a row with a lease in one transaction, send outside it, record the result idempotently by dedupe key), a log-safe error mapper that never includes an address or message body, and a structural test that the new worker's log calls take only ids and codes.

Decision: notices go through the outbox keyed by (item, threshold, due date); a restart between claim and record never sends a second mail; logs carry notice id, recipient user id and a failure code, never an address; every emailed link uses the configured base URL, never the Host header (CSE-18 rule) [V grounding_C section 1b]. Channels in-app and email only; no mail sink exists in the demo, so email delivery is stated as "queued" unless a sink is present and is listed as an owed live check, never claimed sent [V grounding_C section 1d].

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya (platform/audit lens) [SME]: logs are a disclosure surface; ids and codes only [INF].
- Rosalie Thibodeaux [SME]: a duplicate "PM due" email is the fastest way to get notices muted; dedupe by threshold [V grounding_B2 PLN-10].
- A claim lease length for the worker is rule data, lean 5 minutes [U].
- Roles/audit/disclosure: RS. No new permission; the audit event for a failed send keeps the code only.

## Acceptance

### CO-4-AC1: Send failure logs carry no address

- **Given** a mail transport that fails with a reply text containing the recipient address
- **When** the worker or ContactMailer logs the failure
- **Then** the log line contains the notice id, recipient user id and a failure code, and no email address or reply text

### CO-4-AC2: Restart between claim and record sends once

- **Given** a notice claimed by the worker which is stopped after the send and before the record step
- **When** the worker restarts and the same notice becomes eligible
- **Then** the record step is idempotent by dedupe key, the recipient receives one message, and the outbox row ends in a single sent state

### CO-4-AC3: Two workers cannot both claim (negative)

- **Given** two workers evaluating the same organization concurrently
- **When** both try to claim the same notice
- **Then** one claim succeeds and the other skips it, and a stale claim older than the lease is reclaimable once

### CO-4-AC4: Inactive or out-of-scope recipient is dropped (negative)

- **Given** a recipient who is deactivated or has lost view access to the item's site
- **When** the notice is built
- **Then** it is not sent to that person, the role fallback applies, and the drop is logged by id and code only

### CO-4-AC5: Tenant isolation

- **Given** notices for organizations A and B in the same cycle
- **When** the worker runs
- **Then** each notice is claimed and sent inside its own organization transaction, and a B user cannot read an A outbox row (404 on any API lookup)

## Out of scope here

Retro-fix of ContactMailSender's resend with a new token (deferred), push and SMS, quiet hours (none in 1a, ruling listed for Owner in D13).

## Open questions

- Lease length and retry count as rule data.
- Which mail sink the walk uses (none today; owed check).

## Test notes

unit: log-safe error mapper. structural: log calls in the new worker. integration: crash between send and record (fault injection), concurrent claim, isolation class with negative control.

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. ReminderService claim-send-record: claim in reminder_log by the dedupe key before sending, failed rows re-claimed with attempt + 1, a claim left 'claimed' longer than heartbeat_stale_minutes re-claimed (fork K45) with the notifier dedupe key keeping one notice, inactive or out-of-site recipients dropped and logged by id and code only, no address in logs or audit. Tests: PmReminderTests CO4_AC1/AC3/AC5, PMS22_AC4 (drops), PmR3GapTests CO4_AC2 x2 (stuck claim red before the K45 fix, green after; fresh claim untouched).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
