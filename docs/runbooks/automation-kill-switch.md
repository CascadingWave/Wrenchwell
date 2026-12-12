# Runbook: pausing and resuming automation rules (kill switch)

**Date:** 2026-11-06 (Run 4 round R8 docs, CO-6 AC6). **Applies to:** build `5c42baf` and later. **Who:** an
administrator holding `automation.administer` in the organization. Requirements: PLT-57, PLT-61; Addendum D14, A2;
forks K136 and K146 in `docs/requirements/run4-decision-register.md`. Security background:
[../security/run4-threat-model.md](../security/run4-threat-model.md) section 1.

## When to use it

Use the kill switch when rules are doing something unwanted across the organization: a burst of notices, unexpected
work orders, repeated `throttled` or `failed` runs, or an investigation where you want nothing automated to happen.
For one misbehaving rule, **disable that rule** instead (`POST /api/v1/automation/rules/{id}/disable`, `automation.enable`).
Other rules then keep running.

## Pause

1. Open Administration, Automation (`/admin/automation`) and choose **Pause all rules**, or call
   `POST /api/v1/automation/engine` with `{"paused": true, "reason": "<why>"}`. A reason is required.
2. What happens:
   - From the next Worker cycle, **no rule is evaluated**.
   - **Events that happen during the pause are dropped.** The event cursor keeps moving and the events are NOT replayed
     when you resume. Anything that should have happened during the pause has to be done by people.
   - **One note row** is written to the run log for the pause period (outcome `skipped`, reason `engine_paused`), not one
     row per dropped event.
   - Audit: `automation.engine.paused` with who, when and why. Administrators are notified (`automation_engine_paused`).
   - The rule list, rule form, test page and run log all show the banner "Automation is paused", with who paused it,
     when and why.
3. Runs that were already pending finish their remaining actions only after a resume. Each action has an idempotency key
   (run, index), so a done action is never repeated.

## Investigate while paused

- Run log (`/admin/automation/runs`): filter by rule, outcome and date. Export CSV if needed; the export is audited
  `automation.runlog.exported` with the filters and row count.
- Use the **Test** page (dry run) on a suspect rule against a real past event. A dry run writes only a `dry_run` row and
  changes nothing else.
- Fix the rule: an edit creates a new version, which runs only after the rule is enabled again. Or disable or retire it.

## Resume

1. Choose **Resume all rules**, or `POST /api/v1/automation/engine` with `{"paused": false, "reason": "<why>"}`.
2. Rules run again from the next cycle, on new events only. Audit: `automation.engine.resumed`.
3. Check the run log for the first cycle after the resume: expect `executed` or `skipped` rows, no burst of `throttled`.

## What not to do

- Do not stop the Worker to stop rules. That also stops PM generation and reminders (see
  [worker-catch-up.md](worker-catch-up.md)).
- Do not edit `app.automation_engine_state` or the run log in the database. The state trigger requires who and why for
  every pause and resume, and the run log can only be purged through the retention engine.
