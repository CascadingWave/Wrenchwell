---
id: WOM-42
title: "Lifecycle timestamps: occurred-at and recorded-at"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R1a 79ca831 (tests 99fc579, schema 4128ed2); integration Run3 + E2E run3-r1.spec.ts green; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-42; docs/requirements/modules/cmms-business-requirements.md line 115; PR03 1.4; MOB-10 (R-12)"
parent: "WOM-42 (Module A). Evidence SME:MD, AR; RES 10; PR03 1.4."
decisions: ["Addendum D1", "Addendum D15", "Addendum D16", "R-12"]
owner-overlap: "WOM-04 transitions, WOM-17 time entries (R4), WOM-48 inspection date, WOM-30 audit, MOB-09 corrections"
screens: ["scr-wom-detail", "scr-wom-time-add"]
components: []
---

# WOM-42 - Lifecycle timestamps: occurred-at and recorded-at

## Requirement

Full source text: "Timestamps are captured for every lifecycle step (requested, approved, planned, scheduled, started, completed, verified, closed, cancelled) for KPI derivation. Each timestamp has an **occurred-at** (when it really happened; entered by the user or defaulted to now) and a **recorded-at** (server time, never editable). When occurred-at is earlier than recorded-at by more than an admin-set margin, the entry is flagged as a **late entry** and a reason is required. Both are in 1a."

Screens: scr-wom-detail (timeline of steps with both times), scr-wom-time-add (occurred-at input on time entries). Permission area: work_orders (edit to enter occurred-at).

NET-NEW: no lifecycle timestamp store exists. REUSE: the injected `IClock` as server time of record, `AuditColumnsInterceptor` and `created_at`, `client_time` columns [V grounding_A sections 3 and 10]; the business-date and time-zone helpers (`BusinessDate`, site time zone) for display; the margin is rule data via `RuleLookup` (no numeric literal in code, RuleGoverned test). Each transition row on the status history carries `occurred_at`, `recorded_at`, `late_entry` and `late_reason`.

Decision: recorded-at is set by the server in the transition transaction and no endpoint accepts it; a trigger refuses its update (the status history is append-only). Decision: occurred-at may not be in the future and may not precede the previous step's occurred-at without a late reason. Decision: times are shown in the owning site's time zone with the zone named. KPIs use occurred-at (Anil Raman lens). Audit: the existing transition events carry both times; workorders.workorder.late_entry is written when the flag is set.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: KPIs use occurred-at so an order synced days late does not distort cycle time [V grounding_B1].
- Walter Fontaine [SME]: a backdated entry is where audits look first; the reason and flag are part of the record [V].
- Rosalie Thibodeaux [SME]: defaulting to now keeps the common case one tap; backdating is a deliberate field [INF].
- The admin margin default is [U]; seed a small value and let the administrator change it.

## Acceptance

### WOM-42-AC1: Occurred-at differs from recorded-at

- **Given** a technician entering a start two hours earlier within the margin
- **When** they save the transition
- **Then** occurred-at is the entered time, recorded-at is the server time, and no late flag is set

### WOM-42-AC2: Late entry needs a reason

- **Given** an entry whose occurred-at is earlier than recorded-at by more than the admin margin
- **When** saved without a reason, and then with one
- **Then** the first is refused with an inline error on the reason, the second saves with the late flag and reason, and `workorders.workorder.late_entry` is audited

### WOM-42-AC3: Recorded-at cannot be edited (negative)

- **Given** a stored transition and a request that includes a recorded-at value, plus a direct database update attempt
- **When** each is submitted
- **Then** the API ignores or rejects the value and the database refuses the update, and the future occurred-at is refused

### WOM-42-AC4: Tenant isolation and zone

- **Given** two organizations with different time zones
- **When** each views its own order timeline
- **Then** each sees its own site's zone named beside the times, and neither can read the other's history (404)

### WOM-42-AC5: Phone entry

- **Given** a technician on a 320 px phone
- **When** they open the occurred-at field on scr-wom-time-add
- **Then** it defaults to now, backdating is a separate labeled control, and a failed save keeps the typed time

## Out of scope here

Time entries and timers (WOM-17, R4); inspection record date (WOM-48, R3); the correction path for a wrong value (MOB-09).

## Open questions

- Default late-entry margin: seed value is the Developer's choice, recorded in rule data.

## Test notes

backend: trigger on recorded-at, margin from rule data, fake clock. api: rejected recorded-at. e2e: backdate flow, @phone.
