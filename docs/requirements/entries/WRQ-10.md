---
id: WRQ-10
title: "Route requests by category or location"
module: "Work requests (WRQ)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-10; docs/requirements/modules/cmms-business-requirements.md line 36"
parent: "WRQ-10 (Module A). Tags CMP 2/4."
decisions: ["Addendum D2", "BR D5", "Addendum D12"]
owner-overlap: "WRQ-11 categories, WRQ-06 triage queue, WRQ-09 safety reviewers, Teams (Run 1)"
screens: ["scr-wrq-queue", "scr-wrq-intake-admin", "scr-wrq-category-form"]
components: []
---

# WRQ-10 - Route requests by category or location

## Requirement

Full source text: "Requests can be routed by category or location to specific teams or people."

Screens: scr-wrq-category-form or scr-wrq-intake-admin (routing rule setup, category routing), scr-wrq-queue (filter "my teams"). Permission area: requests (administer for rules; triage to see a queue).

NET-NEW: `RoutingRule` data (category and/or location subtree to team or reviewer set). REUSE: teams `app.team` and `app.team_member`, site scope (`HasForSite`), `INotifier` with caller-resolved recipients [V grounding_A sections 4 and 7]. There is no role or team recipient resolver in the notifier, so the rule resolves team members in the service.

Decision: routing a request to a team or reviewer queue is not assignment of work to a person (D5 no auto-assignment); the rule stops at team or reviewer level. Decision: when no rule matches, or the target team is retired, the request goes to the site default queue and the administrator is told; a request is never lost. A rule change applies to new requests only and is audited with before and after: requests.routingrule.updated. A rule never widens visibility beyond a reviewer's site scope.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a rule pointing to a retired team must fall to the site default and flag the admin [V grounding_B2].
- Priya Nair [SME]: a routing change must never expose a request to reviewers outside their site scope [V].
- Rule precedence when both category and location match is [U]; lean: most specific location wins, then category.
- Safety-flagged requests always reach designated reviewers regardless of rules (WRQ-09) [INF].

## Acceptance

### WRQ-10-AC1: Rule routes a request

- **Given** a rule routing category Electrical at Building 2 to Team E
- **When** a matching request is Submitted
- **Then** it appears in Team E's queue and in the all-requests view for users with wider scope

### WRQ-10-AC2: No rule or retired team

- **Given** no matching rule, and a rule whose team was retired
- **When** requests are submitted
- **Then** both go to the site default queue, the retired-team case flags the administrator, and no request is unrouted

### WRQ-10-AC3: Out-of-scope reviewer sees nothing (negative)

- **Given** a rule naming a reviewer scoped only to site 1
- **When** a request from site 2 is routed
- **Then** the reviewer cannot see it (404), and the rule is refused at save with the scope mismatch stated

### WRQ-10-AC4: Rule change is audited and prospective

- **Given** a routed request and an administrator editing the rule
- **When** they save
- **Then** the earlier request keeps its queue, and `requests.routingrule.updated` records before and after

### WRQ-10-AC5: Phone queue filter and tenant isolation

- **Given** a reviewer on a 320 px phone and a user of organization B
- **When** the reviewer applies "my teams" and B requests A's rules
- **Then** the filter fits one column, and B gets 404

## Out of scope here

Auto-assignment of work to people (D5); skills or craft routing (Run 4 and later).

## Open questions

- Precedence when category and location both match: lean most specific location first.

## Test notes

backend: rule resolution table. api: 404 and scope refusal. e2e: routed queue, @phone.
