---
id: PMS-03
title: "Hard limits for regulated PMs"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-03; grounding_B2.md PLN-02 and PLN-08; Addendum Run 4 D5, D6, D11, D13"
parent: "PMS-03 (Module B). Round R2."
decisions: ["Addendum D5", "Addendum D6", "Addendum D11", "Addendum D13", "DB1", "DB3", "PD1", "DI4"]
owner-overlap: "PMS-01 regulated attributes, PMS-13 approval, PMS-12 completion and early-completion rule (R3), PMS-22 reminder service (R3), PLN-02 reschedule guard (R6), PLN-08 exclusions"
screens: ["scr-pm-form", "scr-pm-detail", "scr-pm-compliance"]
components: []
---

# PMS-03 - Hard limits for regulated PMs

## Requirement

Full source text: "Hard limits for regulated PMs: a latest-allowed interval ('complete no later than') and an earliest-allowed window, with early warning before the limit and escalation after it. Applies to rules such as 'at least annually' and 'at least once during the preceding 12 months'. The maximum also applies to meter-triggered PMs: whichever of the meter interval or the calendar maximum is reached first makes the PM due (PR03 4.5). Calendar exclusions (PLN-08) and board moves (PLN-02) never move it. Early warnings and reminders run through the single expiry-and-reminder service owned by PMS-22 (PR03 2.4). AI never changes a hard maximum (PR03 7.9)."

Screens: scr-pm-form (hard maximum value and unit, citation, effective date, warning leads), scr-pm-detail ("Latest allowed date" shown distinct from "Target due"), scr-pm-compliance (days-to-limit, read-only). Permission area: scheduling; the hard maximum is a protected attribute changed only through scheduling.approve under PMS-13.

REUSE: the PLN-09 date class and site zone; `escalation_rule` and `INotifier` in the reminder service (the service arrives in R3; R2 stores the thresholds and computes the dates); `RuleLookup` for warning leads and escalation interval (rule data, new rule-set version, not literals); audit writer. NET-NEW: hard-max fields on pm_schedule (value + unit, citation, interval_effective_date), the derived `hard_max_due_date` per instance (last compliant completion + hard maximum, site-local DATE), effective due = the earlier of target due and hard maximum, an overlay valid for calendar, meter and event triggers, `scheduling.pmcycle.*` facts read by the compliance view.

Decision (D5, D11): the maximum is measured from the previous compliant completion; whether an early completion resets the clock: regulated default is that next due still counts from the previous due date so early completion never extends compliance (RS, D11, to confirm with a practitioner); a PM-level "no reset" flag is the data for this. Warnings at 30, 14 and 7 days before the limit (rule data [INF]) and escalation after it to the supervisor role, repeating; a regulated PM is never auto-cancelled, never consolidated, never auto-suspended (PD1).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: latest allowed date, never floating, early warning and escalation, tamper-evident [V grounding_B1 section 0].
- Raymond Guidry [SME]: regulated list with days-to-limit, short and trustworthy [V].
- Marcus Delacroix [SME]: a drag past the maximum is blocked or warned per PM (PLN-02, R6); in R2 the maximum is shown and enforced in the computed due date [INF].
- The meaning of the "earliest-allowed window" and the early-completion reset are practitioner calls (PR03 OQ1) [U].
- No legal claim: the value and citation are entered by the customer; Wrenchwell stores them and computes dates, it does not state what any authority requires.
- Roles/audit/retention: RS. Warnings, escalations and breaches are audited facts on pm_cycle; hard-max edits are versioned proposals.

## Acceptance

### PMS-03-AC1: Latest allowed date is distinct from the target

- **Given** a regulated annual PM last completed on 10 March 2026 with a hard maximum of 12 months
- **When** the PM detail is opened
- **Then** "Latest allowed" shows 10 March 2027 with the site zone label and the citation, the target due may be earlier but never later, and the effective due is the earlier of the two

### PMS-03-AC2: Hard maximum applies to a meter-triggered PM

- **Given** a regulated PM with a meter trigger of 5,000 hours and a 12 month hard maximum, and the meter interval not reached
- **When** the calendar maximum date arrives
- **Then** the PM becomes due on the maximum date, and the cycle records the trigger kind as hard maximum

### PMS-03-AC3: Exclusions never move the maximum

- **Given** a plant shutdown covering the target date and the maximum after it
- **When** the due date is computed
- **Then** the order is due before the exclusion or within the remaining days up to the maximum, the planner is warned, and the maximum is unchanged

### PMS-03-AC4: Warning once, escalation after breach

- **Given** a limit 7 days away and a limit date passed without completion
- **When** the reminder service evaluates (twice in one day)
- **Then** the warning goes once to the assignee group, after the breach an escalation goes to the supervisor role and repeats per policy, the PM is not cancelled, and the breach is recorded on the cycle

### PMS-03-AC5: Direct change of the maximum is refused (negative)

- **Given** an Active regulated PM
- **When** an editor, a CSV import row, or an API call with actor type ai tries to extend the hard maximum
- **Then** the editor and import cases create a pending proposal under PMS-13 and apply nothing, the AI case is refused and audited, and the maximum in force is unchanged

### PMS-03-AC6: Invalid hard maximum refused (negative)

- **Given** the regulated attributes on scr-pm-form
- **When** the user saves a maximum of zero or a negative value, a maximum shorter than the trigger interval, or a seasonal window that cannot satisfy the maximum (PMS-15)
- **Then** each save is refused with a message naming the conflict and nothing is stored

### PMS-03-AC7: Permission and isolation (negative)

- **Given** a Planner without scheduling.approve and a user of organization B
- **When** the Planner tries to approve a hard-maximum proposal and the B user requests the PM
- **Then** the Planner gets 403, the B user gets 404, and the proposal state is unchanged

## Out of scope here

Reschedule drag guard (PLN-02, R6); the reminder service itself and its catch-up (PMS-22, R3); early-completion reset beyond the default.

## Open questions

- Early-completion reset per regulated rule (practitioner).
- Warning lead values as rule data.

## Test notes

unit: effective due computation across triggers and exclusions. integration: breach recorded on pm_cycle, 403 and 404 cases. e2e: regulated PM detail with both dates.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC1, AC5, AC6, AC7 built and tested (hard maximum overlay, latest allowed on instances and list, protected attribute through proposals).
- Remaining: AC2 (meter PM) is R4; AC4 (warning once, escalation after breach) uses the R3 reminder service. The entry stays Open until then (fork K31).

## Progress note (Run 4 R3)

- R3 adds the hard-maximum warning at hard_max_warn_days through the reminder service (once per threshold) and the immediate regulated overdue notice. Remaining: AC2 (meter PM, R4) and the repeat of the escalation after breach (no repeat rule data yet). Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R2 built AC1, AC5-AC7; R4 adds AC2 (hard maximum overlay on a meter PM: PmMeterTests PMS04_AC3) and AC4 (warning once per threshold, regulated escalation repeating every escalation_repeat_hours, PM not cancelled, the breach recorded on the cycle as hard_max_breached_at, set once). Tests: PmLeftoverTests K49, PmR4GapTests PMS03_AC4.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
