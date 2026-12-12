---
id: FDA-07
title: "Hygiene-design review checklist and skip notice"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-07 (F2.2); grounding G4 (FDA-07); Addendum PD23"
tag: PARTIAL
decisions: ["PD23", "PD25", "D4 (never block finished work)", "D5 (no auto-assignment)"]
owner-overlap: "FDA-14 (R6 release rule uses the same skip notice), FDA-11 (shares the step keys), FDA-13 (R6 attach by flag), FDA-02 and FDA-03 (template content versions)"
screens: ["work-orders/:id (checklist)", "checklists/templates"]
components: ["checklist template food.hygiene_design_review", "step keys choices, notify_roles, notify_on_skip", "M300 notify_on_skip columns", "WorkOrderStepService skip notice", "notification type food_step_skipped"]
---

# FDA-07 - Hygiene-design review

## Requirement

**Hygiene-design review** when food-contact or in-food-area equipment is installed, modified or replaced (work order types the customer marks). A customer-defined checklist, attached as pack data, asks whether the equipment can be cleaned and maintained, whether adjacent spaces can be reached, whether materials and seams suit the use, and whether closed systems can be kept clean. Each step records the answer and the person. Steps are prompts, not a certification. Acceptance (F2): the work order cannot be set to Completed until each step has an answer or a recorded skip with reason; the skip notifies the food safety role. Priority: Should (Pack-1). Open question Q3: who judges, maintenance or quality.

## Grounding

Tag: PARTIAL. REUSE: licensee-authored template, attach rule by type, required-step-or-skip at Completed. NET-NEW (small): the skip notice and richer pack step content. Source: G4 FDA-07, re-verified.

- Attach rules are `work_order_type | asset_class | asset | pack_flag`; any matching rule attaches; no AND of two (`Work.Contracts/ChecklistContracts.cs:98-104`).
- A required step blocks Completed (409 `closeout_missing`), a skip with a reason satisfies it (`Work/CloseoutService.cs:237,262-283`; `WorkOrderStepService.cs:151`); closing finished work is not blocked (D4).
- A skipped step notifies nobody: only a failed step notifies (`WorkOrderStepService.cs:197-207`); the F2 and WOM-27 premise "as skipped safety steps are" does not hold in code (P12).
- Pack template content carries label, type, required, skippable, on_fail, limit keys only; no choices or notify roles (`Work/PackChecklistTemplates.cs:163-169`).
- The immutable-keys trigger of `work_order_step` was last re-created in M128, not M100 (P13).

## Design

- Pack ships ONE `empty_allowed` template `food.hygiene_design_review` with four prompt steps (check, required, skippable, `notify_on_skip true`, `notify_roles [food_safety]`) and an optional "Reviewed by" text step, all labelled starter. No attach rule shipped: the licensee attaches by its own work order types ("install", "modification") on the existing screen (the type is the customer's mark; the flag is the licensee's own first-step wording).
- Additive keys and M300 columns (spec 3.3, 3.8); after a step is stored `skipped` and the step has `notify_on_skip`, one notice `food_step_skipped` to its `notify_role_ids` (else site Administrators), dedupe key the step id, same transaction, audit `workorders.checklist.skip_noticed`. Wording "skipped step recorded".
- Steps are prompts; no certification word (FDA-04 scan).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Food safety lens (Walter Fontaine persona): a skipped hygiene step must reach a person before the machine runs; a silent skip is the gap [SME]. Floor lens (Rosalie Thibodeaux persona): four short questions, one tap each, or it will be tapped through unread [SME].

## Acceptance

### FDA-07-AC1: Completed is refused until each step is answered or skipped with a reason
- **Given** Prairie Foods (organization Alpha, synthetic), an "Install" work order on FP-14 with the hygiene review attached by the licensee's type rule and two steps unanswered
- **When** Dana Ortiz tries to complete it, then answers one step and skips the other with the reason "Seam not reachable until next shutdown"
- **Then** the first attempt answers 409 `closeout_missing` naming both steps, the second succeeds, the step stores the answer, the person and the reason, and one `food_step_skipped` notice reaches the food safety role

### FDA-07-AC2: a skip with no reason and a non-skippable step are refused; the order is not silently passed (negative)
- **Given** the same order and a template whose step 1 is `skippable false`
- **When** Dana skips step 2 with no reason and skips step 1
- **Then** the first answers 422 asking for the reason, the second answers 422 "cannot be skipped", no notice is sent, and nothing about the order changes

### FDA-07-AC3: one notice per skipped step, never across organizations (concurrency and isolation)
- **Given** the skip of AC1 sent with operation id OP-71 and replayed three times, and organization Bravo with the same template code (Nadia Cole)
- **When** the calls run and Nadia reads or skips a step on the Alpha order
- **Then** exactly one notice and one audit row exist, Nadia gets 404 with the same body, no notice reaches Bravo, and a step of an ordinary non-Food template with no `notify_on_skip` sends nothing

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA07_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
