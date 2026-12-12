---
id: PLT-56
title: "Fixed event and action catalog"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Open
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-56; W/grounding_B2.md section 3 PLT-56"
parent: "PLT-56 (Module J). Round R7."
decisions: ["Addendum D14", "Addendum D8", "Addendum D27", "D5"]
owner-overlap: "PLT-55 (rule form), PMS-05 (event feed shared), PLT-58 (deny list), PLT-04 (no egress)"
screens: ["scr-aut-rule-form"]
components: []
---

# PLT-56 - Fixed event and action catalog

## Requirement

Full source text: "Triggers and actions come from a fixed, documented list. Triggers include: work order created, status changed, overdue, meter threshold, downtime over a threshold on an asset, repeat failure within N days. Actions include: assign to a team or queue (never to a named person; D5), set priority, notify, add label, and emit a webhook to an endpoint already configured under PLT-30. No free-form code and no outside call to any destination the licensee has not configured (PLT-04)".

Screen: scr-aut-rule-form (the When and Then pickers list only catalog entries). Permission area: automation.create, automation.edit.

REUSE: named audit events as the event source (same feed PMS-05 uses, Addendum D8), `INotifier` with dedupe key, `WorkOrderCreation` through `IWorkOrderGenerator` (Addendum D2), assignment to teams (app.team), the PLT-04 no-egress structural test [V grounding_A sections 1, 5]. NET-NEW: the event registry file `AutomationEvents`, the allow-listed field set, synthetic time events from the job host (overdue, repeat-failure window) in site-local time.

Decision (Addendum D14, D27): events are audit event names from one registry file (about 8) plus synthetic time events; actions are notify, assign to team or queue, set an allow-listed field (priority, label), and create work order from template (deduped, linked to the origin). There is no webhook action in Run 4 (PLT-30 is slice S5; recorded as a deferral, not a gap) and no status-change action. An action may never name a person (D5). A meter threshold fires once per crossing and re-arms; it does not create an order per reading. Parts triggers wait for Run 5.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya [SME]: a fixed list is what makes a rule log reviewable [V Module J].
- Tension recorded [V]: JD2 allows a configured webhook; roadmap E5 says no outside calls in 1.0; the addendum rules no webhook now.
- Edge cases [INF]: assign to an empty queue fails with a clear run-log reason; overdue judged in the site zone; a synthetic event carries a deterministic id so a restart does not duplicate.

## Acceptance

### PLT-56-AC1: Notify action

- **Given** an Enabled rule "emergency order created, notify On-call"
- **When** an emergency order is created
- **Then** one notice is sent and one run-log row is written

### PLT-56-AC2: Threshold re-arms

- **Given** a meter-threshold rule and three readings above the threshold
- **When** the readings arrive
- **Then** exactly one order is created, and a new crossing after the reading falls below the threshold fires again

### PLT-56-AC3: Named person and unknown action refused (negative)

- **Given** the rule form
- **When** a user tries to assign to Ana, add a webhook, or change a status
- **Then** none is offered, and a direct API call carrying them is refused with 422

### PLT-56-AC4: Overdue in site time

- **Given** an order due on a date at a site in another zone
- **When** the overdue event is synthesised
- **Then** it fires by the site-local date, and a restart does not fire it twice

### PLT-56-AC5: Tenant isolation

- **Given** organizations A and B
- **When** an A event occurs
- **Then** only A rules evaluate and no B record is read or written

## Out of scope here

Webhook (S5, PLT-30); status-change action; parts triggers (Run 5).

## Open questions

- Final event list of about 8: confirm at build.

## Test notes

backend: catalog allow-list structural test; re-arm logic. api: 422. e2e: pickers.

## Progress note (Run 4 R7)

- Built in R7: AC1 (notify to recipients who can view, dedupe), AC3 (named person and unknown action refused), AC4 (overdue in site-local time, once per record, threshold and local day), AC5 (tenant isolation); the fixed catalog AutomationTriggerEvents over existing audit names plus time-based synthetic events. Remaining: AC2 (meter threshold crossing that re-arms) - no meter-crossing source exists and the R7 scope named audit events and time-based synthetic events only; listed for Gate 4. Stays Open.

## Gate 4 note (Run 4)

- Status unchanged (Open, AC2). G4-B10 (K158): an event whose subject type the evaluator cannot resolve fails closed. Until their subject is mapped, rules on checklists.step.failed, schedulefreeze.breakin and requests.request.converted are notify-only (listed follow-on).
