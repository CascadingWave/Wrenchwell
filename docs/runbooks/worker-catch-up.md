# Runbook: Worker catch-up after downtime (PM generation and reminders)

**Date:** 2026-11-06 (Run 4 round R8 docs, CO-6 AC6). **Applies to:** build `5c42baf` and later. **Who:** the IT person
who runs Wrenchwell, plus an administrator of each organization for the checks in the app. Requirements: PMS-10, PMS-11,
PMS-22, PLN-10, CO-4; Addendum D10 and D13; forks K10, K41, K44, K45, K49 in
`docs/requirements/run4-decision-register.md`.

## What the Worker does

The Worker (`backend/src/Wrenchwell.Worker`, health on port 5401) runs a job loop per organization (`OrganizationJobs`).
For Run 4 it runs, in this order:

1. **The PM sweep** (`PmGenerationJobs`). It creates the work orders of PM cycles that have come due, at most once per
   `sweep_minutes` (rule data `scheduling.pm`, default 60). It holds a per-organization advisory lock, so two Workers
   never generate for the same organization at once. Every cycle has a unique key, so a retry, a second Worker or a
   restart never creates a second order for the same cycle (`INSERT ... ON CONFLICT DO NOTHING`).
2. **Reminders and digests** (`ReminderJobs`), then the planner and technician digests.
3. **Automation rules** (`AutomationJobs`); see [automation-kill-switch.md](automation-kill-switch.md).

Each sweep writes a heartbeat row (`app.pm_worker_heartbeat`).

## Detecting that the Worker was down

- **Banner in the app:** the PM schedules list shows "PM generation has not run since {time}" when the last sweep is
  older than `heartbeat_stale_minutes` (default 180). It shows "PM generation has not run yet" when there has never
  been a sweep. The API behind it is `GET /api/v1/scheduling/pm/worker-status` (`scheduling.view`).
- **Health:** `GET /healthz` on port 5401 fails, or `docker compose ps` shows the worker as not healthy.
- **Operator console:** the job monitor shows the background job state.

## Procedure

1. Fix the cause (host, container, database connection) and start the Worker again, for example
   `docker compose -f deploy/compose.yaml --env-file <env> up -d worker`. **Do not** run anything against the database
   by hand, and do not create the missing work orders by hand. The catch-up is automatic and idempotent.
2. **At start the Worker runs one forced PM sweep per organization** (it ignores `sweep_minutes`, `Worker/Program.cs`).
   Missed cycles are worked out from the schedule state and today's date in each site's time zone:
   - **Fixed, non-regulated schedules:** ONE work order is created for the latest overdue cycle. Earlier cycles that
     fell inside the downtime are recorded as `missed` (`scheduling.pmcycle.missed`), so the gap stays visible in the
     compliance facts. Nothing is silently skipped.
   - **Regulated schedules:** the oldest due cycle is generated at once, flagged overdue and escalated to the
     `scheduling.approve` holders at the site. Regulated cycles are never recorded as missed instead of generated (K41).
   - At most `max_open_per_instance` (2) orders are open per asset, and at most `generation_cap_per_cycle` (200) orders
     are created per sweep. Anything over the cap is picked up by the next sweep.
3. **Reminders catch up with deduplication.** For each item only the MOST URGENT threshold that was crossed during the
   downtime is sent, not one notice per missed threshold. The dedupe key (item, threshold, due date, recipient) means
   nobody gets the same notice twice. A reminder that a stopped Worker had claimed but not recorded is re-claimed once
   the claim is older than `heartbeat_stale_minutes` (K45). Failed sends are retried until `reminder_max_attempts` (5),
   then stay failed with code `max_attempts`. Digests go out once per recipient per site-local day, from
   `digest_hour_local` (7). Email is enqueued to the outbox; whether it is delivered depends on the licensee's SMTP
   server.
4. **Checks (administrator, each organization):**
   - The worker banner on the PM schedules list is gone.
   - PM compliance (`/scheduling/pm/compliance`) shows the `missed` cycles of the downtime for non-regulated PMs, and
     the regulated cycles as generated and overdue.
   - The PM look-ahead (`/scheduling/pm/lookahead`) shows no past-due cycle still marked "not generated".
   - The audit trail shows `scheduling.pmcycle.generated` and `scheduling.pmcycle.missed` rows with actor kind
     `system_job`, and `scheduling.reminder.sent` rows for the catch-up digests.
5. Record the incident in the operations ledger ([incident.md](incident.md)).

## What not to do

- Do not lower `sweep_minutes` or `heartbeat_stale_minutes` to "speed up" a catch-up; rule data changes are versioned
  and audited, and the forced start sweep already runs at once.
- Do not run two Workers to clear a backlog faster. It is safe (the lock and unique keys hold) but gains nothing, because
  the second Worker waits on the lock.
- Do not edit `pm_cycle`, `reminder_log` or `pm_worker_heartbeat` rows. They are tenant records under row-level security
  with no delete.
