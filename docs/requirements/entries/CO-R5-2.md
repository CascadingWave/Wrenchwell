---
id: CO-R5-2
alias: "Run 5 CO-2 (file renamed: Run 4 already holds CO-2)"
title: "Run 5 carry-over fixes (CSE-25, CSE-27, O1 and O2, O3) and amended structural tests"
module: "Parts, inventory and purchasing (INV) - Carry-overs and hardening"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Runs/Run5/work/grounding_C.md sections 1a and 1b (rows CSE-25, CSE-27, O1, O2, O3, RV-a, QrLinkTests); grounding_A.md section 3 (tests that break by design) and finding 4; Addendum Run 5 D30, D18"
parent: "Run 5 carry-over list (Run 4 Gate 5 report section 2.1; Run 3 Gate 4 review). Round R4."
decisions: ["Addendum D30", "Addendum D18", "Addendum D26", "RS8"]
owner-overlap: "CO-1 (platform seams), INV-15, INV-33, WOM-21, PMS-17, PLN-06, WOM-62, Run 4 carry-over entries CO-1 to CO-6"
screens: []
components: ["PartLineService (WorkOrderPartLines.cs)", "PmScheduleImport.cs", "DeadlineClocks.cs", "Run 5 amended structural tests"]
---

# CO-2 - Carry-over fixes and amended structural tests

## Requirement

Run 5 fixes, where its changes touch the file, the open findings carried from Runs 3 and 4, and amends on purpose the structural and integration tests that fail by design when the placeholders are replaced. Source text: Addendum D30: "FIX where the code is touched: CSE-25 (WorkOrderPartLines.cs:123) and CSE-27 if in the same file, O1/O2 (PmScheduleImport.cs:221-222) and O3 (Modules.Work/DeadlineClocks.cs:323; corrected at Gate 4, first cited as :325) only where a Run 5 change reaches them (the three open Mediums from Run 4: fix if in a file this run edits, else list in Security findings carried), the PLT-56 AC2 reorder-threshold link (automation rule event `stock.low` is OUT: no new automation events this run; recorded as deferred), project parts roll-up (WOM-62, D18). DEFER the rest with the lean in grounding_C.md."

No screens. Permission: none new.

REUSE (confirmed paths): `backend/src/Wrenchwell.Modules.Work/WorkOrderPartLines.cs` (159 lines, rewritten in R2 for WOM-21); `backend/src/Wrenchwell.Modules.Scheduling/PmScheduleImport.cs:221-222` (PM import touched in R2 by the PM parts reference); `backend/src/Wrenchwell.Modules.Work/DeadlineClocks.cs:323` (corrected at Gate 4: the file is in Modules.Work, line 323) (`OnOrderClosedAsync`, touched only if the Run 5 order close or cancel helper reaches it); `WorkOrderPartRelease.cs` (cancel release now calls the stock service). NET-NEW: tests and the register entries below.

### Fix list (decision per item)

| Id | Where | Run 5 decision |
|---|---|---|
| CSE-25 | `WorkOrderPartLines.cs:123` | FIX in R2 while the file is rewritten: scope and disclosure gap in the part-line path; part cost fields only with `work_orders.view_costs`, print costsVisible and CSV view-AND-export first. |
| CSE-27 | state changes with no audit event | FIX in the part-line path (every stock and part-line transition writes its three-segment event, so no new gap). The other files (WorkOrderTimeEntries, CommentViews, IntakeLinkService, RequestTriageService) are CARRIED unless touched. |
| O1, O2 | `PmScheduleImport.cs:221-222` | FIX first in R2 where the PM import carries part lines: compare set uses the caller's usable export sites (ExportSitesAsync), not the raw export grant; the same pattern is used by the new stock and vendor imports (INV-33-AC9). |
| O3 | `Modules.Work/DeadlineClocks.cs:323` | FIX only if the Run 5 order close or cancel helper reaches `OnOrderClosedAsync` (reserved-part release); hoist the withdrawal helper called from close AND cancel. If untouched: CARRIED and listed in Security findings carried. |
| RV-a | `EnsureOrderOpen` omits Closed | FIX in the new parts issue and return checks: use IsSealed, not a status list. Elsewhere CARRIED. |
| PLT-56 AC2 | no meter-crossing event source | DEFERRED: the `stock.low` automation event is out (D30); the in-app low-stock notice of INV-20 is the alert. PLT-56 stays Open. |
| D1 (walk defect) | PM-generated work order detail scrolls at 320 px | FIX when the parts panel on the work order detail is edited (R2). |
| QrLinkTests.WOM39_AC1_AC2 | flaky about 17 percent | Fix the test (random code containing a 1) if touched; not counted as a regression. |
| Others | I-1, I-2, CSE-26, CSE-17, E8 and F119 | New tables: no DELETE grant; new SECURITY DEFINER functions put pg_temp last; each new table in the catalog and isolation suite with a negative control; no vendor email so CSE-17 does not apply; the legal-hold gap (F119) in RetentionService is fixed if the retention registry is touched for the new record types (D25). |

### Amended structural and integration tests (each with a register entry, never silent)

| Test | Now | Amended to |
|---|---|---|
| `Run3RoundR5aTests.cs:118` | regex forbids stock, on_hand, available, reserved, reservation in the `work_order_part_line` CREATE TABLE text | Keeps reading M039 only; asserts the original table text unchanged and that the new columns arrive only through the Run 5 migration (M060) |
| `Run3RoundR5aTests.cs:187-191` | frontend must contain "Parts are listed here for the record. Stock is not tracked yet." | Asserts the old copy is gone from the parts panel and the new availability copy exists; the string is removed on purpose |
| `Run4RoundR4Tests.cs:182-193` and `:317-320` | `IPmPartsEvents` is exactly one registration and is `NoPmPartsEvents` | Asserts exactly ONE registration and that it is `InventoryPmPartsEvents`, not the no-op (D18); event shapes tests stay |
| `Tests.Integration/Run3/R5aQa.cs` | Not tracked asserts | Asserts availability and structured lines |
| `Tests.Integration/Run3/R6aQa.cs:55` | cost `partsCost` null and `partsText` "Not available" | Orders closed in Run 3 and 4 keep Not available; orders closed after Run 5 with costed lines show the parts cost |
| `Tests.Integration/Run4/PmPartsAndImportTests.cs` | forecast stock label `not_tracked` | Forecast stock label is available, on order or unknown per part; text lines show unknown |
| Form-key test `MEASURED_FORMS` | counts forms from Run 4 | Re-based to include every new `data-ww-form` (see CO-3) |
| Run 5 registry structural tests | none | NEW: event names three segments and unique; verbs in all four places; numbering kinds have sequences for existing orgs; one-open-auto-draft constraint; no DELETE grant on any new table |

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a fix that changes who can export is a behavior change and is listed for Scott [INF].
- Gwendolyn Hebert [SME]: a new stock path that writes no audit event is the same gap CSE-27 names; the rule applies to every movement [V grounding_C 1b].
- Lesson 22 [V grounding_C]: fix rounds introduce regressions; each fix stays local, exposes the exact server decision, and adds a test for the sibling path.
- Whether O3 is reached by Run 5 is [U] until R2 shows the close and cancel helper; the entry records the decision at R4 either way.
- Roles, audit, retention, export: RS.

## Acceptance

### CO-2-AC1: CSE-25 fixed in the part-line path

- **Given** a user with work_orders.view but not view_costs and a user with both, and a work order with costed part lines
- **When** each opens the parts panel, prints the order and exports the list CSV
- **Then** the first sees no part cost in the screen, print or CSV, the second sees them, and the CSV needs the export verb in addition to view

### CO-2-AC2: Every part-line and stock transition is audited (CSE-27)

- **Given** reserve, issue, return, substitute, scrap and release on a part line
- **When** each action completes
- **Then** exactly one three-segment audit event exists per transition, and the registry test finds no part or stock transition without an event

### CO-2-AC3: O1 and O2 export-site compare set

- **Given** a user with PM import at Site A, export only at Site A, and a CSV row for a Site B schedule or storeroom
- **When** the dry run and commit run
- **Then** the Site B row is treated as unknown and not revealed, the compare set uses the caller's usable export sites, and a user with export at both sites sees both

### CO-2-AC4: O3 decision recorded

- **Given** the Run 5 order close and cancel paths
- **When** the build ends
- **Then** either the withdrawal helper is hoisted and called from close AND cancel with a test for the sibling path, or O3 is listed as carried in Security findings carried with the reason that no Run 5 change reaches the file

### CO-2-AC5: IsSealed in the issue check (RV-a)

- **Given** a Closed, a Cancelled and a Rejected work order
- **When** a user issues or returns a part
- **Then** each is refused through IsSealed with 409, and a status list is not used

### CO-2-AC6: Amended tests pass for the right reason

- **Given** the amended tests above
- **When** the structural and integration groups run
- **Then** each amended test fails against the old placeholder behavior (red first) and passes against Run 5, none is deleted without a register entry, and the status file lists every existing-test edit

### CO-2-AC7: Deferred items stay deferred (negative)

- **Given** the deferred list (PLT-56 AC2, CSE-26 beyond new tables, S1 and S4 Tier 2 items not touched)
- **When** the Gate 5 package is written
- **Then** each appears with its lean in Security findings carried, and no `stock.low` automation event exists in the event registry

## Out of scope here

Re-reviewing Run 3 and Run 4 findings not touched by Run 5; new automation events; changing the retention engine's hold semantics beyond F119 if registry-touched; accessibility work (rescinded 2026-11-04).

## Open questions

- Whether CSE-27's other four files are worth fixing in R4 if capacity remains (lean: carry).

## Test notes

unit: none new. structural: the amended tests above plus the Run 5 registry tests. integration: CSE-25 visibility, O1 and O2 compare set, IsSealed refusals, audit-per-transition. e2e: none new; D1 checked in the phone walk.

## Closure

Resolved in Run 5: CSE-25 fixed in the part-line path (costs only with view_costs on screen, print and CSV; verified R4); CSE-27 fixed in the part-line and stock paths (every transition audited); O1/O2 fixed (compare set from the usable export sites, R4); RV-a fixed in the parts issue and return checks (IsSealed); D1 fixed in R2; amended tests each carry a register entry (K186, K197, K204, K205, K214, K215, K225, K226, K245, K246, K248). Carried as Security findings (Gate 5 package): O3 (DeadlineClocks OnOrderClosedAsync, not reached by any Run 5 change), RV-a outside the parts paths (DeadlineClocks.EnsureOrderOpen omits Closed), CSE-27 in WorkOrderTimeEntries, CommentViews, IntakeLinkService and RequestTriageService (not touched), PLT-56 AC2 (deferred by D30), QrLinkTests.WOM39_AC1_AC2 flake (not touched).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
