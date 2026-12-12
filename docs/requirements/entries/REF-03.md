---
id: REF-03
title: "Rule set per appliance, chosen by the customer; advisory panel; provisional clocks"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-03 (S84 84.106(a); S82 82.157(a); D9; SME:CL, WF); decision RF2; grounding G1 (REF-03); Run 14 Addendum RR2, RR3, RR14"
tag: PARTIAL
decisions: ["RR2", "RR3", "RR4", "RR12", "RR14", "RF2", "PEN-17"]
owner-overlap: "REF-02 (rule numbers read by date), REF-05 and REF-06 (attribute history), REF-08 (person-only), REF-29 and REF-30 (R3 and R4 call the port; the repair templates), REF-41 (R4 exceedance creation is the production caller), REF-01 (switch-off blocker), REF-68 (R7 data-quality)"
screens: ["Appliance (refrigerant/appliances/:id, advisory panel and rule set dialog)", "Provisional clocks (refrigerant/provisional, the daily admin list)"]
components: ["attribute ref_rule_set, ref_substance_class, ref_excluded_subsector", "ApplianceAdvisoryService", "GET /refrigerant/appliances/{id}/advisory", "IProvisionalClockPort (Work.Contracts)", "work_order_clock provisional columns (M225)", "POST /refrigerant/provisional-clocks/{clockId}/decision", "GET /refrigerant/provisional-clocks", "RefrigerantProvisionalDigestJob", "clock template ref.provisional", "review template ref.provisional_review"]
---

# REF-03 - Rule set per appliance, chosen by the customer; advisory panel; provisional clocks

## Requirement

**Rule set per appliance, chosen by the customer.** Each appliance record carries a rule set: **84.106 set, 82.157 set, none, or undetermined** (default undetermined). The customer sets it, effective-dated, audited with who and why. The pack shows an **advisory panel**, not a decision: full charge against the weight thresholds in content (per S84 84.106(a): 15 lb; per S82 82.157(a): 50 lb); GWP against the content figure (per S84 84.106(a)(2): above 53); category against the exclusions in content (S84 84.106(a)(3)(ii): residential and light commercial air conditioning and heat pump subsector; 84.106(a)(3)(i): solely ozone-depleting refrigerant falls under Part 82); and the applicability date (S84 84.106(a)(4): Jan 1, 2026). When the rule set is undetermined and the advisory says "likely covered", the pack creates **provisional clocks** that are visible and cannot be silently deleted; the customer's decision converts or voids them with a reason.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(a); S82 82.157(a); D9; SME:CL, WF

Open question (F5 file): Blends and mixed cases; "regulated substance" is defined in 84.3 (not collected) (Q3)

Acceptance (F5 file): an appliance with 20 lb of an HFC with GWP above 53 and no rule set shows "likely covered, rule set not chosen", gets a provisional clock on its first exceedance, and appears on a daily admin list.

## Grounding

Tag: PARTIAL. REUSE: effective-dated, audited, person-only attribute with revision versus correction; rule sets for the advisory numbers. NET-NEW: the advisory read service and provisional clocks.
- Rule set per appliance is a pack attribute: `attribute_definitions` materialized by `PackContentMaterializer.cs:55-65` into `app.attribute_definition` (M092:19-42, `choice` needs choices) and values in `app.attribute_value_history` (M092:55-90, append-only, `changed` = new value from a date, `correction` = same date with a reason of 10 or more characters). `AttributeValueService.SetAsync` (`Assets/AttributeValues.cs:74-140`); route `POST /assets/{id}/attributes/{code}`. No row means undetermined (`Head(rows, asOf)` returns null, `:71`).
- CG7 and CG8 are built (PEN-17): a correction queues recompute; `AttributeRecomputeJob` supersedes every calc run that read the corrected value (`Hosting/AttributeRecomputeJob.cs:18-45`). A back-dated "changed" value is refused when a later value exists or a run read the date (`AttributeValues.cs:240-262`), so a revision found later is a correction with a reason (Q12).
- The source check (import, rule, sync acting as a person) applies only when the attribute is ALSO in the class `protected_fields` (`ClassPackRules.cs:119-133`): both marks are needed (F5-REF-03-3).
- Provisional clocks: nothing found by "provisional" in clock code or schema. `work_order_clock.deadline_status` CHECK is running, extended, paused, satisfied, breached, closed, transferred (M085:50-54). A provisional flag and a decision need additive columns (RR14). The clock blocker covers a regulated-template clock of any subject kind (REF-01).
- Review tasks accept subject kinds `asset` and `pack_record` (M086:38, 71), one open task per template and subject; the existing unique index `ux_work_order_clock_subject_start` (M085:62) makes a clock start idempotent.
- Numbers for the advisory are `rule_value` rows read as of the site-local date (`ClassPackRules.SiteTodayAsync`, `:107-111`). No advisory service exists.

F5-REF-03-1: CG7 and CG8 built, reuse. F5-REF-03-5: "cannot be silently deleted" is already true of every tenant row (no DELETE grant, `tg_reject_delete`); the clock needs only a decided state with a reason.

## Design

- Attributes (content, protected AND in `protected_fields`): `ref_rule_set` (choice `rule_84_106`, `rule_82_157`, `none`, `undetermined`), plus the customer-stated `ref_substance_class` (choice `substitute`, `ozone_depleting`, `blend_or_mixed`, `unknown`) and `ref_excluded_subsector` (bool), because the content carries no class table and no subsector list (Q3; the maps `type_classes` and `gwp_by_type` ship empty and, when a verified content version fills them, the attribute still wins). Writing them is `refrigerant.administer` (class verb `edit_protected`), person only, reason 10 to 500, `changed` or `correction`.
- Advisory service (spec 4.6): `GET /refrigerant/appliances/{id}/advisory?on=`; per set a list of checks (`pass`, `fail`, `unknown`) and a verdict `likely_covered`, `likely_not_covered`, `insufficient_data`; `likelyRuleSet` only when exactly one set is likely; the text is data and never says "applies". It reads the rule-set version in force on the date. It writes nothing.
- Provisional clock (spec 2.3, 4.3, 3.3): additive columns on `work_order_clock` (`provisional`, `provisional_state`, decision person, time, reason), a separate write-once guard trigger (the M085 immutable-keys list is not touched), the Work port `IProvisionalClockPort.StartAsync` in the caller's transaction (R4's exceedance creation is the production caller; R1 tests call the port), template `ref.provisional` (regulated, pack-owned, so the switch-off blocker sees it) and review template `ref.provisional_review` assigned to the coordinator role template. Decision `POST /refrigerant/provisional-clocks/{clockId}/decision` `{decision: convert|void, reason}` with `refrigerant.approve` at the clock's site, person only; convert leaves the clock running and its due date unchanged; void closes it with the reason and closes the review task. No delete path.
- Daily admin list: `GET /refrigerant/provisional-clocks` (report source `pack_provisional_clocks`, tile) and the digest job (one in-app notification per recipient per site per site-local day while an open provisional clock exists; idempotent).
- Audit: `workorders.clock.provisional_started`, `workorders.clock.provisional_decided`; reused `records.attribute.changed` and `.corrected`, `assets.protectedfield.changed` and `.refused`, `workorders.clock.stopped`. Retention: the clock row follows the work order clock rules; regulated.
- Content: `ref_rule_set`, `ref_substance_class`, `ref_excluded_subsector`; rule sets `refrigerant.rule.84_106.applicability` and `.82_157.applicability`; clock template `ref.provisional` (working default length from the F5 repair period, unverified, R3 may point it at the likely set's repair template); review template `ref.provisional_review`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: create provisional clocks whenever the advisory says likely covered; the customer's inaction should not be the product's silence [INF].
- Colette Landry [SME]: the customer decides coverage; a provisional clock must be visible and voidable only with a reason, and the advisory must say "likely", never "applies" [INF]. Disagreement kept: the working default is provisional clocks, voidable with a reason (RF2).

## Acceptance

### REF-03-AC1: advisory shows likely covered, rule set not chosen (source acceptance)
- **Given** organization Alpha, appliance "RTU-4 circuit A" with full charge 20 lb, GWP 2088 entered with its source, substance class `substitute`, no rule set row, content 15 lb and GWP threshold 53 and applicability date 2026-01-01, and Dana Whitfield (`refrigerant.view` at Plant 1)
- **When** Dana calls `GET /refrigerant/appliances/{id}/advisory?on=2027-03-01`
- **Then** the 84_106 set answers weight pass (20 against 15, version, citation), GWP pass (2088 against 53), substance pass, subsector pass, date pass, verdict `likely_covered`; the 82_157 set answers weight fail (20 against 50), verdict `likely_not_covered`; `likelyRuleSet` is 84_106; `ruleSetChosen` is "undetermined"; the text reads "likely covered, rule set not chosen"; nothing is written

### REF-03-AC2: unknown data is unknown, never zero; blends decide nothing
- **Given** appliance "WC-2 circuit 1" with a full charge of 40 lb, no GWP, substance class `blend_or_mixed`
- **When** Dana reads the advisory
- **Then** GWP is `unknown` (no number shown), substance is `unknown` for both sets, both verdicts are `insufficient_data`, `likelyRuleSet` is empty and the text says "not enough data"; a provisional start through the port for this appliance is refused 422 `advisory_not_likely_covered`

### REF-03-AC3: the customer chooses the rule set, effective-dated, with a reason (person only)
- **Given** the appliance of AC1 and Dana holding `refrigerant.administer` at Plant 1 (coordinator template)
- **When** she posts `POST /assets/{id}/attributes/ref_rule_set` `{value: rule_84_106, editKind: changed, effectiveFrom: 2027-03-01, reason: "Counsel confirmed the 84 set applies"}`, and a Technician with only create posts the same
- **Then** Dana's call writes one `records.attribute.changed` row and one `assets.protectedfield.changed` row naming her and the reason, and the advisory afterwards shows `ruleSetChosen` rule_84_106 from 2027-03-01 while a read `on=2027-02-01` still shows undetermined; the Technician call is 403 (`refrigerant.administer` missing) and writes nothing; a later wrong value is changed by a correction with a reason of 10 or more characters, which keeps the old row visible

### REF-03-AC4: provisional clock on a likely covered appliance, listed daily, decided with a reason
- **Given** the appliance of AC1 with the rule set undetermined, a caller transaction (test source ref `exceedance:test-1`) and the pack on at Plant 1
- **When** the caller invokes `IProvisionalClockPort.StartAsync` on 2027-03-01, the digest job runs that night, and Dana later posts `POST /refrigerant/provisional-clocks/{clockId}/decision` `{decision: void, reason: "Counsel says rule set none"}`
- **Then** one review task `ref.provisional_review` and one running clock `ref.provisional` with `provisional_state` provisional exist (`workorders.clock.provisional_started`), the clock appears on `GET /refrigerant/provisional-clocks` with its due date and age, Dana receives one in-app digest, and the void sets `provisional_state` voided, closes the clock and the task with her reason, writes `workorders.clock.provisional_decided`, and removes it from the list; the rows stay readable and nothing is deleted

### REF-03-AC5: convert keeps the clock, a second decision is refused, nobody can delete (negative)
- **Given** a second provisional clock for another appliance and Dana
- **When** she converts it with the reason "Rule set 84 chosen on 2027-03-02", then sends a void for the same clock, and an administrator tries a SQL DELETE as `ww_app`
- **Then** the convert leaves the clock running with the same due date and state `converted`; the void is 409 `provisional_already_decided`; the DELETE is refused (no grant; `tg_reject_delete`); a Technician posting a decision is 403; a decision with a 5 character reason is 422

### REF-03-AC6: replay five times, concurrent decisions, and isolation
- **Given** the port called five times with the same source ref, two coordinators deciding the same clock at once (one convert, one void), and a Bravo administrator
- **When** the calls run, and Bravo reads `GET /refrigerant/provisional-clocks` and posts a decision for an Alpha clock id
- **Then** one review task and one clock exist; exactly one decision wins and the other is 409 `provisional_already_decided`; Bravo sees none of Alpha's clocks and gets 404 on the decision; negative controls NC1 (Dana reads her own list, 200) and NC2 (a Bravo coordinator decides a Bravo clock, 200); with a failing audit writer the start and the decision roll back

## Deferred

The production caller (the exceedance record created in the request of the person who posted the transaction, one chain, one work order) is R4; R1 proves the port, the state and the list. The repair templates the provisional clock may point at are R3. The "provisional clock for an exceedance found only by a recompute" is not created automatically (RR11: a task for a person to confirm). A data-quality item for a blend or an undetermined rule set is R7 (REF-68).
