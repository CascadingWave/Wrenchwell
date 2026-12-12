---
id: HCF-21
title: "Early warning and escalation in hours, to roles the licensee names"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-21 (H-C); grounding G3 (HCF-21); Addendum HR6, HR7, HR9"
tag: PARTIAL
decisions: ["HR6", "HR7", "HR9", "D8 (no SMS)", "PD1"]
owner-overlap: "HCF-20 (same template), HCF-25 (board over-limit from instants), HCF-23 (fire watch reminders are separate), HCF-27 (deferred; same recipient settings), HCF-51 (R3 blocker reads the open clock), HCF-50 (R3: clock keeps running out of service)"
screens: ["healthcare/impairments/:id (clock panel)", "healthcare/settings (leads and roles)", "healthcare/impairments/board"]
components: ["HourClockSweep (strict, lead setting, role recipients, escalation 0)", "clock_template_version columns warn_lead_setting, recipient_setting, escalation_recipient_setting (M270)", "escalation_hours CHECK relaxed to >= 0 (M270)", "ImpairmentInternalLimitJob", "pack_settings healthcare.warn_lead_hours, warn_roles, escalation_roles", "notification types hcf_impairment_warning, hcf_impairment_over_limit, hcf_impairment_internal_limit"]
---

# HCF-21 - Early warning and escalation

## Requirement

**Early warning and escalation.** While an impairment is open, the product warns at admin-set lead times before the limit and escalates when the limit passes, through the single reminder service and notifications (in-app and email in 1a; no SMS). Recipients are roles the licensee names. The lead times ship as empty settings with no default. Acceptance (F6): given an open impairment, a warning lead of 2 hours and a limit of 10 hours, when 8 hours have passed, then the named roles are notified once; when 10 hours and 1 minute have passed, then an escalation is sent and the board marks the record "over limit". Priority: Must (Pack-1). Source: 482.41(b)(8); PMS-22, WOM-33, PMS-21. Open question: who is on call at 2 a.m. (the licensee names roles).

## Grounding

Tag: PARTIAL. F6 core gap HG1 (hour clocks) is stale; the engine is built, three behaviours are missing.

- Built: `ClockHourUnit.Hours` (`Work.Contracts/ClockRun9Contracts.cs:11-14`); columns `due_at`, `last_warned_hours`, `last_escalated_hours` (`M085_ClockEngineHooks.sql:29-45`); `HourClockSweep` breaches once, warns once per recipient through `reminder_log` claims (`Work/HourClockSweep.cs:86-125,150`), escalates after `escalation_hours` (`:133-140`); job every `hour_check_minutes` (5) (`Hosting/HourClockJobs.cs:19-36`; seed `system-seed.json:578-579`). The sweep selects every subject kind (`:50-52`).
- Gap (a): the manifest clock key list has `warn_lead_days` but no hour keys (`Work/PackClockReviewTemplates.cs:60-72`).
- Gap (b): warning recipients are all `view` holders (`HourClockSweep.cs:112-116`); only escalation can name a role (`:134`). HR9 requires named roles.
- Gap (c): `warn_lead_hours` and `escalation_hours` must be > 0 (`M085:89-92`); an escalation at the limit (F6 acceptance: 10h 1 min) needs 0 allowed, otherwise the escalation arrives a whole hour late.
- Gap (d): the sweep runs every 5 minutes, so "over limit" on the board is computed at read from instants (HCF-25), not from the stored status.
- Not usable: `OverdueClockNotifier` counts hours from the end of the due DAY (`Work/OverdueClockNotifier.cs:34-40`).
- Switch-off while a regulated clock is open is already blocked (`Work/PackSwitchBlockers.cs:21-57`).

## Design

- M270 relaxes the escalation CHECK to `0 <= ALL`; the template carries `escalation_hours [0]` and `breach_strict true` so the escalation fires at the first sweep after the limit passes.
- The template names settings, not numbers: `warn_lead_setting healthcare.warn_lead_hours` (empty = no early warning, no default), `recipient_setting healthcare.warn_roles`, `escalation_recipient_setting healthcare.escalation_roles`. The sweep resolves them per site through `PackSettingReads`; an unset role setting sends nothing and the board shows "no recipients named".
- Channels in-app and email; no SMS. Notices are claimed once per recipient and lead by `reminder_log` (existing).
- `ImpairmentInternalLimitJob` (notify-only) sends `hcf_impairment_internal_limit` once when elapsed exceeds the protected internal limit snapshot (HR7) and sets `internal_limit_passed` through the record hook; it never closes, extends or ends a record.
- Never states a response is adequate; the escalation text says "limit passed" and "no response recorded" as facts.
- Clocks keep running when the asset is out of service (HCF-50, R3).

## SME lens notes

AI persona lenses, not experts. Planner lens: the 5-minute sweep means a warning can arrive up to 5 minutes after its instant; the board's own flag does not [SME]. Life-safety lens: named roles, not "everyone who can view" (a night supervisor should not be buried) [SME]. Open: who is on call at 2 a.m.

## Acceptance

### HCF-21-AC1: warning once at 8 hours, escalation after 10 hours 1 minute
- **Given** `healthcare.warn_lead_hours` [2], `healthcare.warn_roles` ["life_safety_officer"], `healthcare.escalation_roles` ["engineering_manager"], Ravi Menon holding the first role and Tom Becker the second, and an open impairment started 2027-06-15 08:00
- **When** the sweep runs at 16:00, again at 16:05, and again at 18:01 and 18:06
- **Then** Ravi gets exactly one `hcf_impairment_warning` (at the 16:00 run, none at 16:05); at 18:01 the clock is breached and Tom gets exactly one `hcf_impairment_over_limit` (none at 18:06); the board marks the record "over limit"; one `reminder_log` claim exists per notice

### HCF-21-AC2: empty settings send nothing and invent nothing (negative)
- **Given** the pack on with `healthcare.warn_lead_hours` empty and `healthcare.warn_roles` unset
- **When** a record runs 9 hours
- **Then** no warning is sent, no role is notified, the clock panel says "no recipients named" and "no early warning set", and no default lead is applied

### HCF-21-AC3: only named roles are told, not every viewer
- **Given** Dana Ortiz holds `healthcare.view` but not a named role
- **When** the warning and escalation fire
- **Then** Dana receives neither; the recipients are only the holders of the named roles at North Campus

### HCF-21-AC4: internal limit is separate from the regulated flag
- **Given** a protected `healthcare.internal_limit_hours` of 6 approved by a second administrator, and a record opened afterward
- **When** the record reaches 6 hours 1 minute, then 10 hours 1 minute
- **Then** at 6h01m `internal_limit_passed` is true and one `hcf_impairment_internal_limit` goes to the escalation roles while `over_limit` is false; at 10h01m `over_limit` becomes true; the job sent nothing twice (DedupeKey) and ended nothing

### HCF-21-AC5: replay, concurrency and isolation
- **Given** two sweep workers at the same instant, and Bravo's impairment with different roles
- **When** both run, and Nadia Cole (Bravo) requests the Alpha clock panel
- **Then** exactly one warning and one escalation exist per recipient, Bravo's recipients are never told about Alpha, and Nadia gets 404 on Alpha's panel; control: Ravi (Alpha) reads it, 200

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
