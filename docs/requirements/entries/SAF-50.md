---
id: SAF-50
title: "Hot work permit template"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-50 (Must, Pack-1); CG G1, G8, G16; G3 grounding SAF-50"
tag: PARTIAL
decisions: ["Addendum S17 (c), (d), (e), (i), (j)", "Addendum S23", "Addendum S27", "Addendum S7", "SFD3", "D4a", "PEN-03", "PEN-39", "SAF-05 (process-critical flag, R4)"]
owner-overlap: "SAF-01, SAF-05 (flag), SAF-47 (field kinds), SAF-13, PEN-03 (clock), PEN-39 (asset pack flags), AST-12"
screens: ["Permit prepare and detail (scr-prm-new, scr-prm-detail)", "Permit template detail (existing, selector fields)"]
components: []
---

# SAF-50 - Hot work permit template

## Requirement

Full source text: "**Hot work permit template.** Fields: location and object to be worked on; dates authorized; the individual responsible for authorizing the work (name and signature); area-inspection confirmation; precautions designated (an admin-defined checklist; the pack ships the skeleton); confirmation that fire prevention and protection requirements of 1910.252(a) were implemented before work begins; fire watch assigned where the admin-defined condition list says so; time the work ended. **Mode follows the asset:** when the asset or area carries the \"process-critical equipment\" flag (AST-12, SAF-05), the permit is **legally required (hard stop)** and is kept on file until the hot work is complete (per source 1910.119(k)(2)); otherwise the permit is **internal (warn and reason)**, because 1910.252 says \"preferably in the form of a written permit\". **Minimum fire watch:** where a fire watch is required, the permit **cannot be canceled earlier than a half hour after the hot work ended** (per source 1910.252(a)(2)(iii)(B)). Extension point: core permit engine; **CORE GAP G8** (a minimum-wait clock; PMS-21 clocks are maximums)."

## Grounding

Tag: PARTIAL. REUSE: per-template `legally_required`, asset pack flags (`AssetService.SetPackFlagAsync`), minimum-wait columns and clock fields, block or reason early close. NET-NEW: data-driven mode selector at creation, anchor field, fire-watch condition, datetime and person kinds, work-ended entry after signing, clock subject `permit`, "until work complete" retention.

- Mode today is per template and per safety item snapshot: `WorkOrderChecklists.cs:173,204`; read `WorkOrderSafetyPanel.cs:157`. Attach rules are positive only (`WorkOrderChecklists.cs:96-114`), so "internal when the flag is not set" is not expressible there.
- Asset pack flag: `AssetService.cs:329`; `ChecklistTargetKinds.PackFlag`.
- Wait anchor is activation: `PermitRules.EnsureMinimumWaitAsync` (`PermitRules.cs:~212-227`) `earliest = issued.AddMinutes(wait)` with `issued = p.IssuedAt`; refusal `permit_minimum_wait_not_reached` 409 (`PermitR5Contracts.cs:41`); reason mode `workorders.permit.cancelled_early` (`PermitService.cs:311`).
- Clock subject kinds `'work_order','calc_run','review_task','asset','location'` (`M085:29`); no `permit`, so PEN-34's "clock with subject permit" was not built (G3).
- No datetime, boolean or conditional-required field kind (`PermitRules.cs` `PermitFieldDef`); fields freeze at first signature, so "time the work ended" cannot be entered later.

SAF findings: (i) PEN-34 acceptance AC6 and F1 assume the wait runs from activation; the source says a half hour after the work ended, so that acceptance does not prove SAF-50. (ii) PEN-34 says one shared minimum-wait gate and a clock subject `permit`; code has two implementations and no permit subject. (iii) F1 treats the mode flip as a rule; code has only a per-template snapshot.

## Design

Rulings: S17 (c), (d), (e), (i), (j); S7 (flag is a protected attribute); SFD3. S17 (j) states the selector is NOT a rule. RS: permits are regulated records; retention.

- Two shipped templates (pack manifest, empty by default, starter): `hot_work_covered` (`legally_required` true, hard stop, `retention_days` 1 after cancel for "kept until the work is complete", S23) and `hot_work_internal` (`legally_required` false, warn and reason). New columns on `permit_template`: `selector_group text` (`hot_work`), `selector_flag_code text` (`process_critical`), `selector_when_flag boolean` (true for covered, false for internal). Selector columns are protected attributes, person-only, audit `checklists.permittemplate.selector_changed`.
- Mode choice: `POST /permits` with `templateGroup` `hot_work` and a subject asset or location. The service reads the asset's pack flag `process_critical` (or the flag of the asset the location resolves to; a location with no asset counts as not flagged) and picks the template of the group whose `selector_when_flag` equals the flag state. Passing a template version id directly for a group member is 422 `permit_mode_selected_by_asset`. The choice and flag state are audited `workorders.permit.mode_selected`; a later flag change never changes an issued permit.
- Fields (starter `hot_work_*`): `location_object` (text, required), `date_authorized` (date, required), `authorizer` (person, required, `role_code` `issuer`; slot 1 signer must be that person), `area_inspected` (choice yes or no, required), `precautions` (text, empty skeleton), `fire_prevention_confirmed` (choice yes or no, required), `fire_watch_basis` (choice from an admin-defined list, empty by default), `fire_watch` (person, `role_code` `fire_watch`, `required_when` `fire_watch_basis` in the admin list), `work_ended_at` (datetime, `post_sign`, required at cancel when the fire-watch condition holds).
- Anchor and condition (S17d): version columns `anchor_field` = `work_ended_at`, `min_wait_minutes` 30 (starter, source number as data with its citation), `min_wait_condition` = {field `fire_watch_basis`, in the admin list}, `early_close` block. `work_ended_at` is written once by `POST /permits/{id}/entries`; a second write is 409 `anchor_already_set`.
- Clock (S17i): `work clock subject_kind` gains `permit`; recording `work_ended_at` starts one minimum-wait clock through the PEN-03 clock service with `earliest_close_at = work_ended_at + min_wait_minutes`; `EnsureMinimumWaitAsync` reads that clock (one owner; the permit-side date arithmetic is removed). With no anchor field the old IssuedAt anchor still applies. Cancel while the condition holds and `work_ended_at` is empty: 409 `permit_anchor_missing` ("Enter the time the hot work ended"); before the earliest time: 409 `permit_minimum_wait_not_reached` naming the earliest site-local time. Compliance report RPT-15 reading is changed to a left join (S11) so the clock shows.
- Roles (S17e): the `person` kind enforces `role_code` at the site; 422 `permit_person_role_missing`.
- Audit: `workorders.permit.mode_selected`, `workorders.permit.work_ended`, `workorders.permit.field_entered`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the half hour is counted from the time the work stopped, not from when the permit opened; the old behaviour would let a long job close right after the torch is off.
- Rosalie Thibodeaux [SME]: a hard stop on every small weld repair gets bypassed; the asset flag deciding the mode keeps the hard stop for the process equipment only (SFD3).

## Acceptance

### SAF-50-AC1: mode follows the asset flag (positive and negative)

- **Given** site Plant 1 (America/Chicago), asset "Reactor feed pump P-101" flagged `process_critical`, asset "Shop bench" not flagged, `hot_work` group loaded
- **When** the planner creates a hot work permit on each on 2027-04-06
- **Then** P-101 gets `hot_work_covered` (hard stop, `mode_selected` audited with flag true), the bench gets `hot_work_internal`; passing the covered version id for the bench is 422 `permit_mode_selected_by_asset`; the flag cleared on 2027-04-07 leaves P-0030 on the covered template

### SAF-50-AC2: wait runs from work ended (acceptance, refusal)

- **Given** a covered permit "P-0030" current, `fire_watch_basis` "Combustibles within 35 feet", issued 2027-04-06 07:00 with the work ended recorded as `work_ended_at` 10:00
- **When** the authorizer cancels at 10:10 and again at 10:31
- **Then** the first is 409 `permit_minimum_wait_not_reached` naming "10:30 AM CDT" (earliest time in the site zone); the second succeeds

### SAF-50-AC3: work ended not recorded (negative)

- **Given** P-0030 with the fire-watch condition true and no `work_ended_at`
- **When** the authorizer cancels at 12:00
- **Then** 409 `permit_anchor_missing`; the old behaviour (30 minutes after issue) does not apply, and `work_ended_at` written twice is 409 `anchor_already_set`

### SAF-50-AC4: no fire watch required, no wait

- **Given** a permit "P-0031" whose `fire_watch_basis` is empty
- **When** the authorizer cancels at 07:20, 20 minutes after issue
- **Then** it succeeds; no clock row exists for P-0031

### SAF-50-AC5: fire watch role enforced (negative)

- **Given** `fire_watch_basis` set and user Pat Neal without the `fire_watch` role
- **When** the permit is saved naming Pat in `fire_watch`
- **Then** 422 `permit_person_role_missing`; with Sam Lee (holds the role) it saves

### SAF-50-AC6: tenant isolation with negative control

- **Given** P-0030 of Alpha, a Bravo user, an Alpha user outside Plant 1
- **When** each reads the permit and records `work_ended_at`
- **Then** both get 404 and no clock exists for them; NC1 the Alpha user at Plant 1 reads it (200), NC2 records an entry (201)

### SAF-50-AC7: automation refused, audit in the same transaction

- **Given** an AI service account and an import that sets `selector_when_flag`, and the audit writer forced to fail on a normal cancel
- **When** each runs
- **Then** the account and import are refused 403 and audited `workorders.permit.actor_refused`; the failed cancel leaves the permit `current` with no clock change; a clock row for P-0030 exists once after a double submission of `work_ended_at` with the same operation id

## Deferred

The process-critical flag itself and its provisioning is SAF-05 (R4, S19); until then a test fixture flag is used. The "who decides covered process" question (F1) stays with counsel (S30).

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
