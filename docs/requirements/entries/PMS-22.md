---
id: PMS-22
title: "Expiry and reminder service (tracker engine)"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-22 and Q8, Q12; grounding_A.md sections 2 and 5; Addendum v1 D13"
parent: "PMS-22 (Module B). Evidence PR03 2.4. Round R3."
decisions: ["Addendum D13", "Addendum D21", "D8", "PD12", "CSE-17"]
owner-overlap: "WOM-50 (tracker screens), PLN-10 (notices), PMS-03 (early warnings), PMS-21 (clock warnings), AST-21 warranty, INV-22/INV-30/INV-01 adopters (later)"
screens: ["scr-ins-tracker-list", "scr-ins-tracker-detail"]
components: []
---

# PMS-22 - Expiry and reminder service (tracker engine)

## Requirement

Full source text: "The regulatory inspection tracker (WOM-50) runs on this engine: its items are PMs with a hard maximum interval, a certificate and an expiry. This row owns the single expiry-and-reminder service (PR03 2.4): certificates, permits, calibration due dates (INV-30), warranty end (AST-21), vendor insurance (INV-22), shelf life (INV-01) and PM early warnings (PMS-03) all use it for dates, lead times, reminders and escalation; those rows refer here and do not build their own."

Screens: scr-ins-tracker-list (expiring in 30/60/90 filter), scr-ins-tracker-detail (reminders sent, thresholds). Permission area: scheduling (scheduling.view to read; thresholds and recipients are set with scheduling.administer).

REUSE: `app.escalation_rule`, `INotifier.NotifyAsync` (`backend\src\Wrenchwell.Modules.Notifications` contracts) with its dedupe key and the outbox, notification types in `Data\Seed\system-seed.json`; the per-org job loop `Hosting\OrganizationJobs.cs`; existing expiry jobs as precedent (`WarrantyAlert`, `PermitExpiry`); the claim-send-record pattern CR-7 (see CO-4). NET-NEW: the generic service API (register item, update date, cancel), the reminder event log with unique key (item, threshold, due date), catch-up and digest logic, notification types for PM and inspection notices.

Decision (D13): ONE service for PM due notices, inspection expiries, clock warnings and planner notices; channels in-app and email only; one digest per recipient per day, immediate only for overdue regulated items; quiet hours none in 1a (listed for Scott); recipients are active users with view at the site (PD12), an inactive user falls back to the role; recipient addresses are never logged (CSE-17). RS (disclosure). Audit: `scheduling.inspection.reminded` and `scheduling.inspection.expired` for tracker items; other adopters use the notification delivery log.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: overdue regulated items escalate and cannot be muted by preferences [V PLN-10].
- Rosalie Thibodeaux [SME]: one digest, not one message per item [V Q12].
- Priya Nair [SME]: reminders are idempotent; a twice-run job sends once; no addresses in logs [V CSE-17].
- Whether the service sends to a deactivated user's role fallback or drops is [U]; lean role fallback.

## Acceptance

### PMS-22-AC1: Threshold fires once

- **Given** an item with thresholds 30, 14 and 7 days and a worker that runs twice in a day
- **When** the 14-day threshold is crossed
- **Then** exactly one reminder is sent (unique key item, threshold, due date) and `scheduling.inspection.reminded` is audited once

### PMS-22-AC2: Catch-up after downtime

- **Given** the worker was down for 10 days across the 14-day and 7-day thresholds
- **When** it restarts
- **Then** a single catch-up reminder is sent for the most urgent crossed threshold, not two duplicates, and the skipped threshold is recorded as covered

### PMS-22-AC3: Completed item stops reminders (negative)

- **Given** an item whose inspection instance is Sealed, and an item registered with no PM
- **When** the next sweep runs
- **Then** the sealed item sends nothing, and the item with no PM is still reminded at its thresholds

### PMS-22-AC4: Digest and recipients

- **Given** 40 items crossing thresholds for one assignee group, one inactive user, and one user without view at the site
- **When** the digest is built
- **Then** each eligible recipient receives one digest, the inactive user is replaced by the role fallback, the user without site access receives nothing, and no recipient address appears in any log line

### PMS-22-AC5: Regulated overdue escalation

- **Given** a regulated item past its hard maximum and a user preference that mutes reminders
- **When** the sweep runs
- **Then** an immediate escalation goes to the supervisor role, the preference cannot mute it, and it repeats at the configured interval

### PMS-22-AC6: Tenant and site isolation

- **Given** items in organizations A and B and a user with scheduling.view at Site A only
- **When** the tracker list is opened with the 90 day filter and an out-of-site item id is requested
- **Then** only Site A items of organization A are listed and the out-of-site id answers 404

## Out of scope here

Adopters (calibration, insurance, shelf life, warranty) wire in later; no push, no SMS.

## Open questions

- Quiet hours (none in 1a; listed for Scott). Fallback for deactivated recipients.

## Test notes

backend: unique key, catch-up arithmetic, digest grouping. integration: log scan for addresses (CSE-17), two workers. api: 404.

## Progress note (Run 4 R3)

- Built in R3: AC1-AC4 (thresholds fire once per item, threshold, due date and recipient; catch-up sends the most urgent; completed items stop; one digest per recipient per site-local day; recipients per fork K44) and the regulated overdue immediate notice that preferences cannot mute; deadline-clock warnings through the same service. Tests: PmReminderTests. Remaining: AC5 repeat at the configured interval (no escalation-repeat rule data yet) and AC6 tracker list with the 90 day filter (screen not built). Stays Open.

## Progress note (Run 4 R4)

- R4 adds AC5's repeat (escalation_repeat_hours, threshold overdue-r<n>), max attempts and the digest hour (rule data v3; PmLeftoverTests K49). Remaining: AC6 is the inspections tracker list scr-ins-tracker-list, built with PMS-23 in Round R5. Stays Open until R5.

## Resolution (Run 4)

- Evidence: Run 4 round R5 (R5a backend, R5b frontend, R5c two-person seal and pre-use corrections; the R5 commit) on branch feature/20261104-wrenchwell-run4. R3/R4 built AC1-AC5 for PM items (thresholds once, catch-up, completed stops, digest and recipients, regulated escalation repeating); R5 adds the inspection sources (inspection due and certificate expiry thresholds, entered certificates reminded - AC5) and AC6 (scr-ins-tracker-list with the 90-day filter, site and tenant scope, out-of-site id 404). Tests: R5LeftoverTests (PMS22_AC3/AC5), InspectionTrackerTests (scope), PmReminderTests, PmLeftoverTests K49; vitest ins-r5b (dueWithin 90).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A5: a same-day digest of newly claimed rows is delivered (the dedupe key names the claimed rows). G4-A6 and CR-7: an unresolvable site zone is refused by the site form (422 timeZone), each reminder or sweep item is isolated, and the worker status flags the zone. Tests: Gate4Stream1Tests G4A5_*/G4A6_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
