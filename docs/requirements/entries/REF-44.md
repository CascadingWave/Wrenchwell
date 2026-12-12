---
id: REF-44
title: "Follow-up verification test record and the pass hand-off"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-44 (F5-REF-44-1); grounding G3 (REF-44), G4 reconciliation 2"
tag: PARTIAL
decisions: ["RR12", "RR18", "RR17", "RR29"]
owner-overlap: "REF-43 (initial test), REF-33 (R3: follow-up clock), REF-20 (R2: rolling window reset), REF-48 (R5: inspection schedule starts at the follow-up test date), REF-45 (outcome anchor), REF-60 (R6 stamps)"
screens: ["refrigerant/exceedances/:id (tests)"]
components: ["pack_record_entry kind followup_test", "IPackEntryHook", "ExceedanceEntryHook", "IFollowUpTestDateSource (R2 port, real implementation)", "audit event refrigerant.exceedance.followup_passed", "config list refrigerant_not_normal_reasons"]
---

# REF-44 - Follow-up verification test record

## Requirement

**Follow-up verification test record.** Same fields as REF-43, plus: whether done at normal operating conditions; if not, the reason (unsafe, or impossible) [V S84 84.106(e)(2)]. A passed result closes the verification link and records the date used as the start of the inspection schedule (REF-48) and of the rolling window reset (REF-20). Acceptance (F5): a follow-up test marked "not at normal conditions" requires a reason from the content list.

Priority: Must (Pack-1). Source (F5): S84 84.106(e)(2), (l)(7); S82 82.157(e)(2). Open question: none.

## Grounding

Tag: PARTIAL. Source: G3 REF-44, F5-REF-44-1; G4 reconciliation 2; G2 REF-20.

- Same entry machinery as REF-43; `list` field kind for the reason list and layout `required_when` for the reason (Run 12 field kinds).
- F5-REF-44-1: the inspection schedule (REF-48, R5; RR18: the regulated PM instance activates at the FOLLOW-UP TEST DATE) and the rolling window reset (REF-20, R2) read the follow-up pass as their anchor; all rounds must name the same kind and status: entry kind `followup_test`, status `held`, with fields `performed_on` and `result` (G4: the start record reads a `performed_on` date and a `result`). R4 exposes the anchor two ways: the audit event `refrigerant.exceedance.followup_passed` and a read port `IFollowUpTestDateSource` (R2 port, default null; R4 implements it from the earliest held follow-up entry and enqueues a Run 9 recompute request for series key `appliance:<asset id>` on each pass)`.
- The follow-up 10-day clock is R3's (start from a held initial test); satisfying it and the repair window on a pass is R4's hook (`SatisfySubjectClockAsync` is internal today, so the hook runs inside the Work module through the public port added by R4).
- RR17 and G3 REF-45-1: entries are human only, so the pass is a person's entry.

## Design

- Entry kind `followup_test` (spec 2.2): fields of `initial_test` plus `normal_operating_conditions` (bool) and `not_normal_reason` (list `unsafe`, `impossible`, required when false); statuses `held`, `failed` (R3 H6 vocabulary); `performed_on` derived.
- `ExceedanceEntryHook` (runs in the entry transaction through `IPackEntryHook`, generic additive interface; if R3 provides an equal hook R4 reuses it):
  - `held`: write `refrigerant.exceedance.followup_passed {applianceId, exceedanceId, passedOn (site-local date), entryId}`; if every leak is `repaired` or `not_repaired` with a reason, complete the repair task and satisfy the follow-up clock; otherwise leave them open and return the warning `leaks_unresolved` (the result carries the leak ids). The entry itself is always saved (recording is never blocked).
  - `failed`: linked `repaired` leaks return to `identified` with a status reason naming the test; no new window; the follow-up review task is completed with outcome `failed_back_to_repair` (R3 H6, so the next held initial test can start a new clock); audit `refrigerant.exceedance.followup_failed`.
- The earlier-date rule for the follow-up clock start (initial pass date or normal operating date) is R3's.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician lens: on some systems normal operating conditions only come back days after the repair; the form must let him say so and why [INF].
- Compliance lead lens: the pass date drives the next inspection schedule; one date, one place, never retyped [INF].
- Counsel items stay recorded: when exactly an appliance "continues to leak" (Q2) is not decided here.

## Acceptance

### REF-44-AC1: not at normal conditions requires a reason from the list (source acceptance)
- **Given** an exceedance with a repaired leak and Marcus Reyes
- **When** he saves a `followup_test` with `normal_operating_conditions` false and no reason, then with reason `unsafe`
- **Then** the first is 422 naming `not_normal_reason`, the second saves with the reason from the content list; a reason not in the list is 422

### REF-44-AC2: a pass closes the verification link and hands off the date
- **Given** an exceedance at RK-1A, all leaks `repaired` or `not_repaired` with a reason, repair clock due 2027-03-31, follow-up clock running
- **When** Marcus saves a `followup_test` `held` performed 2027-03-24
- **Then** the repair task is completed and the follow-up clock satisfied on 2027-03-24, `refrigerant.exceedance.followup_passed` is written with `passedOn` 2027-03-24 in the same transaction, `IFollowUpTestDateSource` returns 2027-03-24 for RK-1A and one recompute request exists for series `appliance:<RK-1A id>`, and the exceedance detail shows the link closed

### REF-44-AC3: a pass with an unresolved leak is saved but does not satisfy the window
- **Given** one leak still `identified`
- **When** Marcus saves the `held` follow-up test
- **Then** the entry is saved and the event is written, the clocks stay open, the response lists the unresolved leak ids with the warning `leaks_unresolved`, and the repair clock keeps its due date

### REF-44-AC4: a failed follow-up resets repaired leaks and restarts nothing
- **Given** leak 1 `repaired` and the repair clock due 2027-03-31
- **When** Marcus saves a `followup_test` `failed` on 2027-03-22
- **Then** leak 1 returns to `identified` with a status reason naming the test, `refrigerant.exceedance.followup_failed` is written, the repair clock due is unchanged, no new window is opened, and a later held initial test starts a new follow-up clock (R3)

### REF-44-AC5: the day 12, 20, 30 case across the chain
- **Given** start 2027-03-01, a `failed` initial test on 2027-03-13, new repair, a `held` initial test on 2027-03-21
- **When** the R3 hook starts the follow-up clock and Marcus records the follow-up on 2027-03-31
- **Then** the follow-up due is 2027-03-31 (21 March plus 10 days), the repair window still ends 2027-03-31, and the pass on day 30 satisfies both on time

### REF-44-AC6: replay and concurrency
- **Given** the `held` follow-up request sent twice with the same operation id, and two technicians saving a `held` follow-up for the same exceedance at once
- **When** the calls arrive
- **Then** the first pair writes one entry and one `followup_passed` event; the race writes two entries (both are facts) but the clocks are satisfied once and the hand-off event is written once per entry with the same anchor date rule (earliest `passedOn` wins for the schedule start, R5)

### REF-44-AC7: permission and isolation with negative control
- **Given** a user without `refrigerant.create`, an API key, Ravi Shah (Depot South only), Nadia Cole (Bravo)
- **When** each saves a follow-up test on Alpha's Harbor record
- **Then** the user gets 403, the API key is refused, Ravi and Nadia get 404 with the same body, no clock changes and no event is written; negative control NC1: Marcus saves, 200; NC2: Marcus reads the anchor, 200

## Deferred

The inspection schedule that starts at the pass date is R5 (REF-48); the rolling window reset is R2 (REF-20) reading the same event or port; both must name the entry kind and status given here (reconciliation).
