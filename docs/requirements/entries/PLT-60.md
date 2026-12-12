---
id: PLT-60
title: "Rule system actor and provenance"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-60 (PR03 7.5); W/grounding_B2.md section 3 PLT-60"
parent: "PLT-60 (Module J). Round R7."
decisions: ["Addendum D14", "Addendum D24", "Addendum D2"]
owner-overlap: "Module I AIF-04 (shared actor model), PLT-22 audit schema, PLT-58 (deny list)"
screens: ["scr-aut-run-log", "scr-wom-detail"]
components: []
---

# PLT-60 - Rule system actor and provenance

## Requirement

Full source text: "Rule actions run as a named system actor with scoped permission, not as the administrator who saved the rule. Any record or change a rule makes shows 'created by rule X' with the rule's identifier, never a user's name. The system-actor model is general and shared with Module I: the audit schema (PLT-22) carries an actor type (human, import, API, rule, AI) and a provenance link, and an AI suggestion accepted by a person is attributed to that person with AI provenance (AIF-04), never to a system actor".

Screens: scr-wom-detail (header shows "Created by rule R-nnnn name" on rule-made orders), scr-aut-run-log. Permission: the actor is the system actor with the rule's tenant and site scope only; it cannot exceed the rule's sites.

REUSE: `SystemActor.Id` (01900000-0000-7000-8000-000000000001) and the job pattern that sets `ActorContext.ActorKind=SystemJob` inside `IUnitOfWork.RunAsync` (Hosting WorkOrderClockJobs.cs:27-33), `IsSystem` site access in WorkAccess.cs, `WorkOrderCreation` through `IWorkOrderGenerator` (D2) [V grounding_A section 1]. The audit actor kind `rule` is added in round R1 (Addendum section 5). NET-NEW: actor kind value `rule` with provenance link to the run id, the "created by rule" display, a structural test that no rule path passes a human user id to services.

Decision: actions run in the rule creator's tenant and site scope as the system actor, never with the saving administrator's identity. A renamed rule keeps its resolvable identifier. Audit rows made by a rule carry actor kind rule and the run id.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Brennan [SME]: a record must never imply a named person did what a rule did [V Module J].
- Edge cases [INF]: system actor never approves (D2); saving admin deactivated does not change behavior; accepted AI suggestions are attributed to the person, which is outside this build.

## Acceptance

### PLT-60-AC1: Created by rule

- **Given** a rule that creates a follow-up order
- **When** it runs
- **Then** the order header reads "Created by rule R-0007" with the rule name, and the audit actor kind is rule with the run id as provenance

### PLT-60-AC2: Saving admin deactivated

- **Given** the Administrator who saved the rule is deactivated
- **When** the rule next fires
- **Then** it runs unaffected as the system actor

### PLT-60-AC3: Renamed rule still resolves

- **Given** a rule renamed after it made records
- **When** an old record is opened
- **Then** it still resolves to the rule by identifier

### PLT-60-AC4: No human identity on rule paths (negative)

- **Given** the build
- **When** the structural test scans the rule execution code
- **Then** no path passes a human user id to a service, and a rule cannot approve or sign (the system actor never approves)

### PLT-60-AC5: Scope limit and isolation

- **Given** a rule scoped to Site A and organization B
- **When** the rule's action targets a Site B record, or B requests the rule's records
- **Then** the action is Skipped as out of scope, and the B request answers 404

## Out of scope here

AI provenance paths (Module I).

## Open questions

- None.

## Test notes

backend: actor kind and provenance asserted on audit rows. structural: no human id on rule paths. api: 404.

## Resolution (Run 4)

- Evidence: Run 4 round R7 (R7a backend, R7b frontend; the R7 commit) on branch feature/20261104-wrenchwell-run4. Rule system actor: actions run as the system actor with actor kind rule and name 'Rule R-nnnn <name>', run id as provenance on audit rows, rule-created orders carry source rule and created_by_rule_run_id and show 'Created by rule'; a deactivated saving admin does not stop the rule; renamed rules resolve by code; no human identity on rule paths (structural scan); scope limits enforced by the engine. Tests: AutomationEngineTests (PLT60_*), Run4RoundR7Tests.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-B1: a row counts as rule-caused only with actor kind rule AND the system actor; a client X-Client-Operation-Id with the automation prefix is refused 400 operation_id_reserved. G4-B2: the engine and dry run use the ENABLED version's sites. Tests: Gate4Stream2Tests G4B1_*/G4B2_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
