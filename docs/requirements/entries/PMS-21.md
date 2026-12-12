---
id: PMS-21
title: "Deadline clocks"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-21; grounding_B2.md section 4 (PEN-01); grounding_A.md sections 2 and 5; Addendum Run 4 D20, D4, D12, D24"
parent: "PMS-21 (Module B). Round R1."
decisions: ["Addendum D20", "Addendum D4", "Addendum D12", "Addendum D24", "PK1", "PK8", "PK9", "PD1"]
owner-overlap: "PEN-01 (rule types as data; the compute function and its table tests), PMS-05 event trigger (start events, R4), PMS-14 retire guard (R2), PLN-08 and PLN-09 arithmetic, WOM-06 response clock (existing)"
screens: ["scr-clk-template-list", "scr-clk-template-form", "scr-clk-wo-panel"]
components: []
---

# PMS-21 - Deadline clocks

## Requirement

Full source text (amended by AM-01, Run 9 R1b; the text before is in docs/requirements/run9-amendment-log.md): "Deadline clocks: a deadline equals a start event plus a length in days, hours or months, a fixed date, or a capped two-input rule, counted by stored parameters (PEN-01, 02, 03); a pack-defined pause is allowed (PEN-04); the version used is the one in force on the start-event date (PEN-05), with extension requests tracked (reason, request date, new deadline, cap). Used for refrigerant leak repair (30 or 120 days) and verification tests (10 days), and available for any rule. Arithmetic (PR03 4.4, inlined here; PMS-05 and PLN-09 are Must): the start event is an admin-defined event (PMS-05) recorded with its date and time; days are counted in the site time zone (PLN-09); whether the start day counts and whether a deadline on a non-working day moves are set by the cited rule in the pack (to be set with a practitioner); clocks can chain (closing a repair clock starts a verification clock), each link keeping its own start event and cap; a wrong start record is corrected by audited addendum that recomputes the deadline and keeps the old one. Each clock instance records the pack content version and effective date it was created under; in-flight clocks keep that version until an admin approves a migration (PR03 6.11). Regulated clocks are exempt from auto-suspend (PMS-14). Writes to the start, extension or due date record the actor type (PR03 7.5). AI never sets, moves or extends a deadline or runs a clock calculation (PR03 7.9)."

Screens: scr-clk-template-list and scr-clk-template-form (templates with a "try it" calculator), scr-clk-wo-panel (clock panel on the work order detail). Permission areas: clocks (clocks.administer for templates, clocks.view to read) and the existing work_orders area for instances.

REUSE (confirmed): `app.work_order_clock` with `rule_type` and `parameters` jsonb, events `workorders.clock.started|paused|resumed|stopped|breached|retargeted`, in `backend/src/Wrenchwell.Modules.Work/WorkOrderClocks.cs` and `backend/src/Wrenchwell.Data/Migrations/Sql/M030_WorkOrderCore.sql`; site calendar and business minutes (`backend/src/Wrenchwell.Modules.Tenancy.Contracts/BusinessClock.cs`); `app.escalation_rule` and `INotifier` for warnings (the D13 service lands in R3); `RuleLookup` for caps and warning leads; the unimplemented `IDeadlineClockExtension` in `backend/src/Wrenchwell.Packs.Contracts/PackContracts.cs` (zero consumers, left as a seam). NET-NEW: `clock_template` and `clock_template_version` (code, version, effective dates, citation, kind duration | fixed_date | capped | working_days, unit, length, cap days, start_day_counts, end_inclusive, roll forward | back | none), a pure function `ComputeDue(template, startLocalDate, calendar)` returning due date and a plain-words explanation, the clock to template-version link, chaining, the three screens, `clocks.template.created|versioned|retired`, a structural test banning literal clock lengths in code, tests (PEN-01 owns the rule-type table).

Decision (D20): instants (UTC) are stored for starts so hour clocks stay possible; pause and resume and hour-based clocks are PEN-02..05 and not built. In-flight clocks keep their template version until an administrator approves a migration. The AI never computes or sets a clock. Extension request fields are reason, request date, new deadline and the cap check.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Colette (refrigerant clocks) [SME]: arithmetic must be exact; the counting parameters are data, shown on the clock panel in plain words [V grounding_B1 section 0].
- Walter Fontaine [SME]: a wrong start record is corrected by addendum, never edited; the old deadline stays visible [V].
- Marcus Delacroix [SME]: clocks sit next to PMs on the planner's list, regulated clocks keep running while an asset is out of service [V PD1].
- Whether the start day counts and whether a non-working deadline rolls are practitioner calls ("counsel to confirm") [U]; the screen ships no regulatory number and no legal-applicability claim: templates are record-keeping aids, not certification.
- Extension permissions are not in the registry: lean request with work_orders.edit and approve with work_orders.approve (existing verbs) [INF, RS].
- Roles/audit/retention: RS. Clock records on regulated work are retained, never purged; template versions are retained.

## Acceptance

### PMS-21-AC1: Start day counted or not is template data

- **Given** a 30 day template and a start event at 23:30 on 1 March site time
- **When** the template says start day not counted, then (separate template) start day counted
- **Then** the due date is 31 March for the first and 30 March for the second, the explanation text names the rule, and no code change is needed to switch

### PMS-21-AC2: Chained clock keeps its own start and cap

- **Given** a leak repair clock of 30 days closed on day 12
- **When** the closing starts the 10 day verification clock
- **Then** the second clock has its own start event and cap, the first clock's record remains unchanged, and both show on scr-clk-wo-panel as a chain

### PMS-21-AC3: Extension beyond the cap refused (negative)

- **Given** an open clock with a 30 day length and a 120 day cap and a user with work_orders.edit
- **When** they request an extension to day 130, then to day 100 with a reason
- **Then** the first is refused with an inline error naming the cap and nothing is stored, the second is stored as a request with reason, request date and new deadline, and it takes effect only when approved by another user (the requester cannot approve their own)

### PMS-21-AC4: Wrong start corrected by addendum

- **Given** a clock whose start event was entered on the wrong date
- **When** an authorised user records a correction with a reason
- **Then** the deadline is recomputed from the corrected date, the old deadline and the old start stay visible and are never overwritten, and `workorders.clock.retargeted` is audited with the actor type

### PMS-21-AC5: In-flight clock keeps its template version

- **Given** an administrator with clocks.administer who publishes version 2 of a template while three clocks run on version 1
- **When** the three clocks are read and a new clock starts
- **Then** the three show version 1 and their original due dates, the new clock uses version 2, `clocks.template.versioned` is audited, and a migration of in-flight clocks is a separate approved action

### PMS-21-AC6: Site zone decides the day (Auckland)

- **Given** a site in Pacific/Auckland and a start event at 23:30 local on 31 December (UTC is still 31 December 10:30)
- **When** the clock is computed
- **Then** the start counts as 31 December local, the due date is computed from that local date, and the panel shows the zone label

### PMS-21-AC7: Permission, tenant and site isolation (negative)

- **Given** a Planner with clocks.view only, a user of organization B, and an order at a site outside the caller's sites
- **When** the Planner saves a template, the B user requests A's template id, and the out-of-site user opens the clock panel
- **Then** the Planner gets 403, the other two get 404, and nothing is stored

## Out of scope here

Pause, resume and hour clocks (PEN-02..05); event catalogue and event triggers (PMS-05, R4); auto-suspend exemption and the retire block (PMS-14, R2); the rule-type table of expected due dates (PEN-01).

## Open questions

- Extension request and approval verbs and events (lean existing work_orders verbs and the `workorders.clock.*` family).
- Counting defaults per template come from a practitioner.

## Test notes

unit: ComputeDue table tests. structural: no literal clock lengths. integration: isolation class for the new tables with negative control, version pinning, chain. e2e: template form and calculator, clock panel.

## Resolution (Run 4)

- Evidence: Run 4 rounds R1a-R1c on branch feature/20261104-wrenchwell-run4 (commits bfd14f4, 1a9761e and the R1c commit). Deadline clocks on work orders (DeadlineClocks: start idempotent, extension request/decide with separation, correction append-only, close with reason, satisfy + chain on close, breach by site-local date in the clock job) and scr-clk-wo-panel. Warnings at warn_lead_days go through the R3 reminder service (PMS-22). Tests: Integration Run4/DeadlineClockApiTests (AC1-AC7); vitest clocks-r1c; E2E run4-r1 (desktop and 320 px).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A8 and CR-5 (K157): a start correction may not be before the order was created, and may not move the due past the extension-cap bound. With no extensions allowed, or no cap, the bound is the original due. Status is re-derived and the breach audit is kept. Self-review CR-11, CR-14, CR-15, CR-17:
  - an extension is capped from the earlier of the original and current start, both when requested and when approved;
  - a clock with a pending or approved extension is not corrected (409);
  - a mistaken correction can be reverted.
  Tests: Gate4Stream1Tests G4A8_*, Gate4SelfReviewTests CR5_*/CR11_*/CR15_*/CR17_GivenMistaken*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 1 (Run 4)

- Evidence: Review fix round 1 commits fa29172 and 49833e5 on branch feature/20261104-wrenchwell-run4. F3: Cancel and Decline close the order's running and extended deadline clocks in the same transaction: status closed, reason order cancelled / order declined, audited workorders.clock.stopped. Breached clocks stay breached, and the breach job never breaches a closed clock. F6: the breach audit records the real old status (running or extended). F10: the dead extension branch of the correction is removed. F8: one savepoint per clock in the breach job, so one unresolvable zone does not stop the others; failures are counted. Tests: ReviewFix1Tests F3_*/F6_*/F8_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 2 (Run 4)

- Evidence: Review fix round 2 commit (see the round 2 STOP IDLE) on branch feature/20261104-wrenchwell-run4. G5/G6 (K177): the breach job loads only due clocks (one savepoint each); cancel or decline withdraws the pending extension requests of the clocks it closes. Tests: ReviewFix2Tests G5_*/G6_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 3 (Run 4)

- Evidence: Review fix round 3 commit (see the round 3 STOP IDLE) on branch feature/20261104-wrenchwell-run4. H2 (K182): cancel or decline withdraws every requested extension of the order's deadline clocks (breached included); extension requests and approvals on a cancelled or declined order are 409, so a breached clock is never revived. Tests: ReviewFix3Tests H2_*.
- Disposition: resolved, verified by automated tests (red-first at d38e672 plus siblings, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).
