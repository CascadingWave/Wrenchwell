---
id: CO-R6-4
title: "Audit and clocks: O3 withdraw pending extensions on close, RV-a kept by ruling, CSE-27 four unaudited changes (carry-over)"
module: "Work orders (deadline clocks); Requests (intake links, comments, triage); Audit"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1, commit 1be2139 (K277, K279): O3 withdraws pending extensions on close; RV-a kept as is (the seal answers 409, pinned; SF-R6-8, RS10); four CSE-27 events audited in the same unit of work. Disposition: resolved, integration verified."
source: "Runs/Run6/work/grounding_C.md sections 3.3, 3.4, 3.5; Run 3 Gate 5 report (CSE-27 row, line 154); Run 5 Gate 5 report s.2-3; Overseer ruling file; scope.md 'MUST CARRY IN'; code Work/DeadlineClocks.cs:217-223, :323-346, :362-396, Work/WorkOrderClocks.cs:65-69, Work/WorkOrderTimeEntries.cs:298-312, Work/CommentViews.cs:134-140, Work/IntakeLinkService.cs:331-344, Work/RequestTriageService.cs:191-206"
parent: "Run 5 carry-overs O3, RV-a, CSE-27. Round R1 (clock KPI inputs and audit before the reports that read them)."
decisions: ["Addendum D24", "Addendum D21", "Addendum D7", "RS (audit, retention)", "RS10 (RV-a kept as is)"]
owner-overlap: "Run 4 deadline clock rows (DC6, DC7), Run 3 request intake rows (intake link, comments, spam), PLT-22 (audit), PLT-23 (retention), RPT-09 (clock compliance KPIs), RPT-15 (clock breaches)"
screens: []
components: ["DeadlineClocks.OnOrderClosedAsync", "DeadlineClocks.WithdrawPendingExtensionsAsync (new helper)", "EnsureOrderOpen", "ExecutionEvents / RequestEvents / CommentEvents constants", "docs/audit/event-catalog.md", "audit registry structural test"]
---

# CO-R6-4 - Audit and clocks (O3, RV-a, CSE-27)

## Requirement

Three open items that touch audit truth and clock evidence. Re-read on main 04482a9 (2026-11-09). The Run 6 reports list clock decisions, breaches and the audit of requests, so the events and statuses must be correct before they are read (RPT-09, RPT-15, RPT-05).

### O3 - closing an order leaves Requested extensions open (OPEN, Medium)

- `Wrenchwell.Modules.Work/DeadlineClocks.cs:323-346` `OnOrderClosedAsync` satisfies every open clock (`DS.Open`: running, extended, breached; `ClockContracts.cs:317`), audits `workorders.clock.stopped`, and starts a chained clock (DC7). It has NO handling of `WorkOrderClockExtension` rows. `OnOrderCancelledAsync` (`:362-396`) has the withdrawal loop: every extension of the order's deadline clocks with `Status == ES.Requested` becomes `ES.Withdrawn` with `DecidedAt = clock.UtcNow`, `DecisionReason = why`, audited `workorders.clock.retargeted` (cause = the transition). Called from `Wrenchwell.Modules.Work/WorkOrderClocks.cs:65` (close) and `:69` (cancel and decline).
- Defect: after a close the extension stays Requested forever. Approving is refused (`DecideExtension`: `:154` `EnsureOrderOpen` plus the status check, 409 "no longer open") so no wrong due date is possible, but the request shows as pending in any list or KPI of pending extensions and there is no audit of its end.
- Fix: hoist the cancel path's withdrawal block into one private helper `WithdrawPendingExtensionsAsync(WorkOrder w, string why, string cause, CancellationToken ct)` and call it from BOTH `OnOrderClosedAsync` (why "order closed", cause close) and `OnOrderCancelledAsync` (unchanged text). It runs after the clock loop and covers extensions of clocks in every status (a breached clock stays breached; its request is withdrawn). RS wording ruling: the decision reason text is "order closed". Same transaction, audited per extension as the cancel path writes it. Mirror any notice the cancel path sends (check `notices` use in the cancel path before adding one; none is added if the cancel path sends none).
- Chained clock (DC7) interplay: the chained clock created at close is NOT a pending request; it is unaffected by the withdrawal (it has no extension yet).

### RV-a - EnsureOrderOpen omits Closed (KEPT AS IS BY RULING RS10)

- `DeadlineClocks.cs:217-223` `EnsureOrderOpen` refuses only Cancelled and Declined; `IsSealed` (`WorkOrderStateTable.cs:22`) also contains Closed. A running clock exists on a closed order only when started by the chained template at close (DC7). Using `IsSealed` would block extension requests on that follow-up deadline, which is its purpose. Ruling (Addendum D24, RS10): keep the behaviour, document it, pin it. Deliverables: a code comment on `EnsureOrderOpen` stating the deliberate omission and naming DC7; a sibling test that pins "a chained running clock on a closed order accepts an extension request and approval" and "a clock on a cancelled order refuses both (409)"; the item stays on the list for Owner (product ruling). No behaviour change.

### CSE-27 - four state changes with no audit row (OPEN, Medium per Run 5, Low per Run 3)

Rule (`docs/audit/event-catalog.md`, Run 3 addendum D1): every event is `module.entity.transition`, held in per-module constants, and a structural registry test fails until the catalog document and the constants agree. New events are added to the constants AND the catalog in the same change. Each is written in the same transaction through `IAuditWriter.WriteAsync` immediately after the `SaveChanges` (the pattern used everywhere). Sites as re-read:

| # | Site | Change with no audit row | New event (three segments) | Payload (never personal text) |
|---|---|---|---|---|
| 1 | `Work/WorkOrderTimeEntries.cs:298-312` `FlagOverLimitAsync` (called from `:281`, on a GET of the time sheet) | `e.LimitNotifiedAt = now`, owner told | `workorders.timeentry.limit_flagged` (constant beside `ExecutionContracts.cs` `workorders.timeentry.*`) | work order id and number, time entry id, limit hours, started at; once per timer (LimitNotifiedAt makes it once) |
| 2 | `Work/CommentViews.cs:134-140` `StampShownAsync` (requester read paths, `PublicIntakeService.cs:479`) | `FirstShownToRequesterAt = now` (evidence for the edit window, Run 3 ruling 6) | `comments.comment.first_shown` (beside `comments.comment.posted/edited/...`) | comment id, request id, shown at; once per comment, never the text |
| 3 | `Work/IntakeLinkService.cs:331-344` `OnUserDeactivatedAsync` | reviewer rows set `Active = false`; only a link that falls below the minimum is audited (`requests.intakelink.disabled`) | `requests.intakelink.reviewer_deactivated` | link id, reviewer user id, `by_system` true; one per row |
| 4 | `Work/RequestTriageService.cs:191-206` `T.RestoreSpam` | after `FinishAsync` the retention stamps of the request are rewritten (`RetainUntil = DateOnly.MaxValue`, `eligible_kept` to `running`) | `requests.request.retention_released` | request id, number of stamps, new retain-until; RS (retention and audit): stricter than folding into `spam_restored` |

Grounding_C leaned toward payload-only for #3 and #4 (Run 3 note); this entry chooses a separate event for all four under the conservative rule (an audit and retention change gets its own row). Writing an audit row on a read path (#1, #2) is acceptable because those handlers already `SaveChanges` in a writable transaction; the rate is bounded (one per timer crossing, one per comment).

**REUSE (confirmed paths):** `IAuditWriter`, `AuditEntry`, `WorkOrderEvents.ClockRetargeted`, `WorkOrderEvents.ClockStopped`, `ES.Requested`, `ES.Withdrawn`, the audit registry test family, `docs/audit/event-catalog.md`. **NET-NEW:** the helper `WithdrawPendingExtensionsAsync`; four event constants and four catalog rows. No migration, no permission, no new table. Retention record types are unchanged.

**Blast radius.** O3: the close path (`CloseoutService` to `WorkOrderClocks.OnTransitionAsync`), reopen (extensions withdrawn stay withdrawn: stated in the change note), any "pending extension requests" list or KPI, the approver queue. CSE-27: the audit module only gets more rows (hash chain and seals unaffected), the event catalog, audit viewer filters, and Run 6 audit and compliance reports that filter by event name. Risk Low-Medium.

**Permissions.** No new verb. The audit rows are system-written in the actor's transaction; reading them is governed by the audit area (unchanged).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read, [SME], [INF], [U].
- Walter Fontaine [SME]: a deadline decision is evidence; a request that nobody ended is a hole in the record when an auditor asks who decided what [INF].
- Walter Fontaine [SME]: a retention date that changes without a trace is the finding an auditor writes first [INF].
- Priya Nair [SME]: audit completeness is a platform promise, not a module nicety; one structural test keeps the catalog honest [INF].
- Marcus Delacroix [SME]: an extension on a follow-up clock after close is plausible for a regulated follow-up inspection, so RV-a stays open until a practitioner says otherwise [SME, U].
- The wording "order closed" and the choice of a separate retention event are orchestrator defaults, to confirm (RS) [U].

## Acceptance

### CO-R6-4-AC1: O3 red test, close withdraws a pending extension
- **Given** a running regulated deadline clock with a Requested extension and a second order whose clock is breached with a Requested extension
- **When** each order is closed through the normal close path
- **Then** each extension is `withdrawn` with `decided_at` set, no decider, decision reason "order closed", each writes one `workorders.clock.retargeted` row with cause close in the same transaction, the clocks are satisfied (running) or stay breached as before, and the pending-extension count of the order is 0 (`DeadlineClockApiTests`)

### CO-R6-4-AC2: O3 sibling, the cancel path stays green
- **Given** the existing cancel-path test (G6, extension withdrawn on cancel)
- **When** the order is cancelled and, separately, declined
- **Then** the extension is withdrawn with the cancel or decline text (unchanged), the audit cause is the transition, and the code path uses the same helper (a structural or unit check that the loop exists once)

### CO-R6-4-AC3: O3 negative, an approval after close is refused and nothing dangles
- **Given** a closed order whose extension was withdrawn by AC1
- **When** an approver tries to approve the withdrawn extension
- **Then** the answer is 409 with the existing no-longer-open code, the due date is unchanged, and a late-closed regulated clock keeps `late` in its `clock.stopped` event

### CO-R6-4-AC4: RV-a pinned
- **Given** a closed order with a chained running clock started at close, and a cancelled order with a clock
- **When** an extension is requested on each
- **Then** the chained clock on the closed order accepts the request (200, decision flow works), the cancelled order answers 409 `invalid_transition`, a code comment names RV-a and DC7, and the item is listed for Owner

### CO-R6-4-AC5: CSE-27 #1, over-limit timer audited once
- **Given** a running timer past the limit rule and an order time sheet read twice
- **When** the time sheet is opened
- **Then** one `workorders.timeentry.limit_flagged` row exists with actor system, org, site, work order and entry ids and the limit, the second read adds none, and a forced failure after the stamp rolls back both the stamp and the audit row

### CO-R6-4-AC6: CSE-27 #2, first shown audited once without text
- **Given** a requester-visible comment not yet shown to the requester
- **When** the requester reads the status page twice
- **Then** one `comments.comment.first_shown` row exists carrying ids and the time but no comment text, the stamp never changes after, and an internal comment is never stamped or audited

### CO-R6-4-AC7: CSE-27 #3, reviewer deactivation audited
- **Given** a user who is an active reviewer on two intake links, one of which stays above the minimum and one that falls below
- **When** the user is deactivated
- **Then** two `requests.intakelink.reviewer_deactivated` rows exist, the link below the minimum also writes `requests.intakelink.disabled` with by_system, and the other link stays enabled

### CO-R6-4-AC8: CSE-27 #4, retention release audited
- **Given** a request marked spam (stamp set) and then restored
- **When** the restore completes
- **Then** `requests.request.spam_restored` and `requests.request.retention_released` are both written in the same transaction (stamp count and retain-until in the payload), the stamps read `RetainUntil = DateOnly.MaxValue`, and a purged stamp is untouched

### CO-R6-4-AC9: Registry, catalog and isolation
- **Given** the four new constants
- **When** the structural registry test runs and a user of organization B reads the audit list
- **Then** it passes only when `docs/audit/event-catalog.md` lists all four with the same names, every name has three segments, and organization B sees none of organization A's rows (404 for a direct id)

## Out of scope here

A new "withdrawn" notice for the close path unless the cancel path sends one; changing `IsSealed`; audit of read access; the retention policy values.

## Open questions

- RV-a for Owner: may a chained clock on a closed order take an extension (kept yes by RS10)?
- Spec-accuracy note: grounding_C and the Run 5 report call O3 Medium and the CSE-27 line numbers drifted (RestoreSpam now 191-206); the Run 3 report rated CSE-27 Low. This entry follows the Run 5 rating.

## Test notes

integration (T-I): Run4 `DeadlineClockApiTests` (O3, RV-a), Run3 `IntakeLinkTests`, `CommentRetentionTests`, `PublicIntakeTests`, a triage test for spam restore, a time-entry test; each CSE-27 site gets one test with a forced-failure rollback case for #1. structural (T-S): the audit registry test over the new constants and the catalog document. Run the Run 4 clock suite whole as the regression net.
