---
id: FDA-40
title: "Correction record (light), reclassification"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-40 (REG 117.150(c)(1), (c)(2), (d); SME:RT, WF; core gap CG1); grounding G5 (FDA-40); Addendum PD28"
tag: PARTIAL
decisions: ["PD28", "PD10", "FD4", "PD1", "DI2"]
owner-overlap: "FDA-39 (corrective action), FDA-41 (offer of either type), FDA-42 (closure), FDA-36 (review)"
screens: ["pack-records/new?type=fda_correction", "pack-records/:id (reclassify dialog)"]
components: ["record type fda_correction (layout v1, regulated)", "POST /pack-records/{id}/reclassify", "permission verb food.reclassify", "module status reclassified"]
---

# FDA-40 - Correction record (light), reclassification

## Requirement

**Correction record (light).** A smaller record for a timely fix of a condition or practice inconsistent with the customer's allergen or sanitation controls, or a minor and isolated problem that does not directly affect product safety. It stores what was found, what was done, the performer and time, and the person who classed it as a correction. A person chooses "correction" or "corrective action"; the system never decides, and a supervisor can reclassify with an audited reason. Acceptance (F2): from a failed checklist step the user reaches either record in two taps; reclassifying keeps the first record in the history. Priority: Should (Pack-1). Source: 21 CFR 117.150(c)(1), (c)(2), (d); SME:RT, WF. Open question Q8 (where "minor" ends) stays with counsel and the customer.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Same machinery as FDA-39. A closed regulated record cannot be reopened (`Retention/PackRecordService.cs:586-600`, 409 `record_sealed_regulated`); no reclassify action exists (per grounding: not found by `reclassif`).
- A layout `module_statuses` entry is moved only by its module route (`PackRecordService.cs:441-442`); the addendum path on a closed record is `ActionAddendum` (`Retention/PackRecordR12Support.cs:278`).

## Design

- Record type `fda_correction`, regulated, simple, statuses `draft`, `open`, `closed`, `reclassified` (module status). Fields: `found_at`, `what_found`, `what_done`, `performed_by`, `classed_by` (the person who classed it), `late_reason`, write-once `source_kind` and `source_id`. No field says "minor".
- `POST /pack-records/{id}/reclassify` (`food.reclassify` at the site, person only, operation id): body `toRecordType`, `reason` 10 to 1000. Source and target are the two food action types, in either direction. Creates the target draft by `source_ref reclassify:<id>` copying shared fields only (decision and verification fields stay empty), links both records both ways.
- Open source: status moves to `reclassified` and seals. Closed source: status stays; a dated addendum "Reclassified to <number>: <reason>" is added; it is never reopened. `food.action.reclassified` audits reason and both ids. Both records stay readable and printable.
- Nothing computes the class; rule, import, sync, API key, service account and AI are refused with `food.action.reclassify_refused` in its own unit.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Floor lens (Rosalie Thibodeaux persona): from a failed step the choice between the two records must be two taps with the two names side by side, no hidden default [SME]. Quality lens (Walter Fontaine persona): a record first classed as minor and later judged serious must leave both records visible, never overwrite [SME].

## Acceptance

### FDA-40-AC1: supervisor reclassifies an open correction, both stay
- **Given** Alpha Foods, site Plant 1, an open correction C-0007 about a missing allergen label, and Lena Ruiz holding `food.reclassify`
- **When** Lena reclassifies C-0007 to a corrective action with reason "Label error affected two lots, needs evaluation"
- **Then** C-0007 is `reclassified` and sealed, a new draft corrective action exists with `found_at` and what-happened copied and the decision fields empty, both link to each other, `food.action.reclassified` is audited with the reason, and both are readable

### FDA-40-AC2: closed record, replay and non-supervisor (negative)
- **Given** a closed correction C-0003, Tom Becker without the verb, and the same reclassify sent five times by Lena (two at once)
- **When** Tom calls reclassify and Lena reclassifies C-0003
- **Then** Tom is refused 403; Lena's call adds one dated addendum on C-0003 and creates exactly one corrective action (`source_ref reclassify:<C-0003>`); C-0003 stays `closed` and is never reopened; a second reclassify of a `reclassified` record is 409 `record_sealed_regulated`

### FDA-40-AC3: actors and tenants
- **Given** an AI assistant, a rule, an import, an API key, and Bravo's administrator Nadia Cole
- **When** each calls reclassify on Alpha's record
- **Then** the four non-person callers are refused with `food.action.reclassify_refused` carrying the actor kind, one row each; Nadia gets 404 with the same body as an unknown id; nothing changes

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA40_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
