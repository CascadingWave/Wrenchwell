---
id: PMS-11
title: "Overdue rule and compliance counting"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-11 and cross-row Q4, Q9, Q10; Addendum v1 D10, D11; grounding_A.md section 2"
parent: "PMS-11 (Module B). Evidence SME:MD, SME:RG, SME:WF. Round R3."
decisions: ["Addendum D10", "Addendum D11", "DB3", "DG2"]
owner-overlap: "PMS-10 (open-order suppression), PMS-12 (completion), PLN-14 (fact capture), PLN-10 (overdue notices), PMS-03 (hard max)"
screens: ["scr-pm-compliance", "scr-pm-detail"]
components: []
---

# PMS-11 - Overdue rule and compliance counting

## Requirement

Full source text: "Overdue rule: an overdue PM stays visible and is counted under one stated rule (completed by due date divided by due). Optional consolidation if the next PM comes due while one is open. A regulated PM is never auto-cancelled and escalates when overdue. The rule states, and the KPI definition is versioned with results snapshotted by version (PR03 4.3): the grace window (admin-set, default none), how cancelled, skipped, suspended and consolidated PMs are counted (to be set with a practitioner), floating due dates, and the site time zone."

Screens: scr-pm-compliance (cycle facts with the formula text on the tile and the definition history), scr-pm-detail (overdue chip with age). Permission area: scheduling (scheduling.view to read; scheduling.administer to version the definition).

REUSE: `WorkOrderOverdue` job pattern (due date before site date, once per order per site date, savepoint per item) in `backend\src\Wrenchwell.Modules.Work\WorkOrderOverdue.cs`; rule data through `Data\RuleLookup.cs` and `rules.rule_set` with new versions for new values; site date from `WorkOrderNotices.SiteDateAsync`. NET-NEW: overdue evaluation on `pm_cycle`, the KPI definition version (rule data, D11), the grace setting and counting table, consolidation. Fact capture is PLN-14.

Decision (D11, defaults to confirm with a practitioner): overdue = site-local today is later than due date plus grace; grace defaults 0 days for regulated and 3 days for non-regulated, as rule data. Counting defaults [INF]: skipped-with-reason and suspended are excluded from the denominator; cancelled counts as not completed unless the reason is asset retired; consolidated counts as completed only if the surviving order completes by the earlier due date. Each outcome (cancelled, skipped, suspended, consolidated) is a listed value on `pm_cycle` and each KPI definition version states excluded or counted. Optional consolidation merges only non-regulated PMs (D9, D10). A regulated PM is never auto-cancelled, never consolidated, escalates when overdue and cannot be muted. RS (audit, retention): definition versions and cycle facts are retained and never purged (D25). Audit: `scheduling.pmcycle.consolidated`, `scheduling.pmcycle.missed`, `scheduling.pminstance.missed`; the definition change is audited as a rule-data version.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Raymond Guidry [SME]: wants one stated rule and the formula visible on any compliance tile [V DG2].
- Marcus Delacroix [SME]: overdue stays visible; consolidation is optional and per PM [V DB3].
- Walter Fontaine [SME]: regulated overdue escalates and cannot be cancelled by consolidation or by rules (PLT-58) [V].
- Colette Landry [SME]: a due date is a local date; completion at 00:30 on 1 Apr in Pacific/Auckland is late even if UTC says 31 Mar [V grounding_B1].
- Counting of cancelled, skipped, suspended, consolidated and the default grace values are [U] until a practitioner confirms; listed for Scott.

## Acceptance

### PMS-11-AC1: Grace and site-local lateness

- **Given** a non-regulated cycle due on the 10th with grace 0, and a site in Pacific/Auckland
- **When** the order is completed on the 12th, and separately completed 1 Apr 00:30 local for a 31 Mar due date
- **Then** the first is counted late under grace 0 and compliant under grace 3, and the second is late because the comparison uses the site-local date, not UTC

### PMS-11-AC2: Regulated is never cancelled or consolidated (negative)

- **Given** a regulated PM overdue by 5 days with consolidation enabled on the tenant and an automation rule that cancels overdue orders
- **When** the next cycle opens and the rule fires
- **Then** the regulated order stays visible and open, is escalated, the cancel and the consolidation are refused, and nothing is audited as consolidated

### PMS-11-AC3: Consolidation of a non-regulated PM

- **Given** consolidation is on for a monthly non-regulated PM whose previous order is still open at the next due date
- **When** the next cycle comes due
- **Then** one open order remains, the earlier cycle is recorded Consolidated on `pm_cycle`, and `scheduling.pmcycle.consolidated` is audited

### PMS-11-AC4: Definition versions and snapshots

- **Given** a KPI definition version 1 with grace 0 and a snapshot taken under it
- **When** an administrator with scheduling.administer saves version 2 with grace 2
- **Then** old snapshots still show version 1, new results use version 2, the tile shows the formula text, and a user without scheduling.administer cannot save and sees the control disabled with the reason

### PMS-11-AC5: Counting outcomes and isolation

- **Given** cycles skipped with reason, suspended, cancelled (asset retired) and consolidated, in organizations A and B
- **When** an A user opens scr-pm-compliance and a B user requests an A cycle id
- **Then** A sees each outcome counted or excluded per the active definition version with the rule listed, B receives 404, and a user with no site access sees nothing

## Out of scope here

Computing compliance KPIs and reports (Run 6); fact capture is PLN-14.

## Open questions

- Counting of the four listed outcomes and default grace values (practitioner).

## Test notes

backend: overdue as pure function of site date, grace, outcome table. integration: two organizations. api: 404, permission disabled-with-reason. e2e: tile shows formula.

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. Grace and site-local lateness on pm_cycle (grace_days_applied, kpi_definition_version snapshot), regulated never suppressed or consolidated, consolidate policy, versioned pm_kpi_definition (append-only), scr-pm-compliance (facts table, counting rule per outcome in the KPI panel, never the word compliant). Tests: PmGenerationTests PMS11_AC2/AC3, PmCompletionTests PMS11_AC1/AC4, PLN14_AC5 (other organization and out-of-site rows never listed), PmR3GapTests PLN14_AC4; vitest pm-r3b compliance; E2E run4-r3 compliance 'on time'. Note: the facts route is a scoped list (no per-cycle GET), so 'B requests an A cycle id' is proven as 'never listed'.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A7: the KPI definition's formula text is built from the saved counts and grace values; an effective date in the past is refused 422. A second approver is listed, not built. Tests: Gate4Stream1Tests G4A7_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
