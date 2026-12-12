---
id: REF-70
title: "AI and automation limits, proven structurally"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-70; grounding G5 (REF-70); Run 14 Addendum RR29, RR2, RR7"
tag: REUSE
decisions: ["RR29", "RR2", "RR7", "RR11", "DI4", "DI6", "AIF-05", "AIF-08", "AIF-12", "PLT-58"]
owner-overlap: "REF-08 (protected attributes, R1), REF-23/38 (calculation actor, R3/R4), REF-36 (start record decision), REF-46 (extension), RegulatedActorGuard, FLT-54/55 pattern (Run 13)"
screens: ["Rules screen help text (existing)", "No AI draft control on refrigerant records"]
components: ["RegulatedActorGuard", "RegulatedActorGate", "CalculationServices actor refusal", "AutomationEvaluator regulated gate", "layout key ai_draft", "structural tests in Run14"]
---

# REF-70 - AI and automation limits, proven structurally

## Requirement

AI never edits full charge, category, GWP, rule set, covered status, thresholds, method, start or exceedance dates, clocks or extensions, and never runs a leak-rate or clock calculation [V DI4; AIF-05]. AI does not draft inspection, verification, extension, plan or EPA-notice content [V AIF-08: regulated inspection content]. A defect class is confirmed by a person. The pack hides AI draft buttons on these records. Rules may read them and notify; they may not create or alter clocks, or sign or close (PLT-58).

Acceptance (F5): the closeout assistant (AIF-12) offers no draft on a leak inspection record; a rule that targets a clock field is refused. Priority (F5 file): Must (Pack-1). Source: DI4; DI6; AIF-05; AIF-08; AIF-12; PLT-58; PR03 7.9; SME:CL, WF. Open question: none.

## Grounding

Tag: REUSE (RR29). No AI feature exists on disk (Gate 5 section 7: AIF-14 not built); the acceptance is structurally testable only, and the AIF-12 half is owed until an AI feature ships.

- `SharedKernel/RegulatedActorGuard.cs:17-23` allows only ActorKind.User and refuses sources `import_batch, rule, sync, ai, system`; gate for pack records `Modules.Retention/PackRecordR12Support.cs:240` (`RegulatedActorGate`); refusal event `records.regulatedaction.refused`.
- Calculations refuse non-person actors (`Modules.Calculations/CalculationServices.cs:297-299`, 403 `calculation_actor_not_allowed`, audited); `ICalculationRunner` doc (`CalculationContracts.cs:232-233`: Automation, Rules and AI may not reference it).
- Rules never subject a pack record (`AutomationEvaluator.cs:99-110`); pack legal stops keep regulated clocks regulated (`PackLegalStops.cs:109-116`); Run 13 tests `Run13RoundR5Tests.cs` FLT-54/55 (:69-152) and the sync pin F1066 (:322-330); rules help text (:141).
- Protected attributes are guarded by class data `protected_fields` (FL3, `VehicleAttributeBatch.cs`, `ClassPackRules.cs`); RR2 marks them in both `protected: true` and `pack_config.protected_fields`.
- F5-REF-70-2: "a rule targeting a clock field is refused" needs the refrigerant and clock fields absent from the rule action allow-list (K134); confirm and pin with a test that enumerates them.

## Design

- No new runtime behavior except one content key: additive layout key `ai_draft: false` (validated by the loader, default false for regulated types) on every regulated refrigerant record type (exceedance, inspection, verification test, extension, plan, EPA submission, retirement, ALD alert). The closeout assistant, when it exists, must read it; a structural test proves the key is present and that the frontend `features/refrigerant` tree renders no draft or "suggest" control.
- Structural test set (red first, Run14 folder), all table-driven from the pack content and the endpoint registry so a later round's field or route is covered automatically:
  1. Every protected field (rule set, covered status, category, GWP, full charge, charge method, thresholds, site method, start and exceedance dates, clock due dates, extension dates) appears in both `protected` and `protected_fields` (RR2).
  2. For every refrigerant write route and each non-person source (import_batch, rule, sync, ai, system, API key): 403 `regulated_action_person_only` and an audited refusal; the person on the same route is allowed (negative control).
  3. `ICalculationRunner` refuses Automation, Rules and AI actors for `leak_rate_*` and the shadow calculation; the self-test route runs for a person only.
  4. Rule action allow-list contains no refrigerant, clock or appliance attribute field, and `pack_record`, `refrigerant_transaction` and `refrigerant_exceedance` are not rule subjects; a rule created through the API with a clock field target is 422 and a stored rule that names one is `denied_regulated` at evaluation.
  5. No AI tool or feature is registered against a refrigerant record type or route (scan of the AI registry returns none).
  6. A rule may read and notify on refrigerant data (positive control): a notify-only rule on an exceedance record status fires.
- Rules help text on the rules screen: "Rules may notify; they never create or change a clock, sign, close or change a refrigerant record." (labelled starter).
- Audit: no new event; refusals reuse `records.regulatedaction.refused`. RS: roles and the person-only gate. Pack rule: AI never signs, certifies or drafts regulated text.
- The AIF-12 half ("closeout assistant offers no draft on a leak inspection record") is recorded as owed until an AI feature exists; the structural key and test make the future build fail closed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME:CL, INF]: if software suggests a due date and it is wrong, the owner is the one who signed; the people who sign must be people.
- Compliance manager [SME:WF, INF, U]: a notify-only rule on an overdue clock is welcome; a rule that moves a date is not.

## Acceptance

### REF-70-AC1: a rule that targets a clock field is refused (source acceptance)
- **Given** Dev Patel creating a rule on exceedance record RX-3 with action "set field `repair_due_date`" and another with "create clock"
- **When** each is saved through the rules API
- **Then** both are 422 with the message that rules may notify only, nothing is stored, and a rule "notify compliance managers when a refrigerant clock is overdue" is accepted (positive control)

### REF-70-AC2: the closeout assistant offers no draft on a leak inspection record (structural, owed on the AI half)
- **Given** the loaded pack content
- **When** the structural test lists every regulated refrigerant record type
- **Then** each carries `ai_draft: false`, `features/refrigerant` contains no draft control, and the AI registry has no tool for these types; the closeout assistant check itself is recorded as owed until AIF-12 exists

### REF-70-AC3: non-person sources refused on every write route (negative, table-driven)
- **Given** every refrigerant write route found in the endpoint registry (appliance attribute edit, transaction post and correct, exceedance create, test record, extension, plan sign, inspection release, import accept) and six sources
- **When** each source calls each route
- **Then** every combination returns 403, each writes `records.regulatedaction.refused` with the actor kind, no row changes; the person with the verb succeeds on the same route (NC1) and a person without the verb gets 403 `forbidden` not `regulated_action_person_only` (NC2)

### REF-70-AC4: AI and rules cannot run a leak-rate or clock calculation
- **Given** appliance RTU-4 with a pending addition
- **When** an Automation, Rules or AI actor calls the calculation runner for `leak_rate_annualized`
- **Then** it is refused 403 `calculation_actor_not_allowed`, audited, and no run is stored; Maria Ortega posting the addition runs it (positive control)

### REF-70-AC5: protected attribute edit by import, rule and AI is refused and audited
- **Given** RTU-4 with full charge 120.000 lb
- **When** an import batch, a rule action and an AI actor each try to set `ref_full_charge` to 200.000
- **Then** each is refused, each refusal is audited, the stored value stays 120.000 and its history has no new row; Dev Patel (`refrigerant.edit`) changes it with a reason and the history records `changed` (RR3)

### REF-70-AC6: replay and concurrency
- **Given** a refused request replayed five times with one `X-Client-Operation-Id`, and a person edit racing a rule action on the same field
- **When** both run
- **Then** each refusal is audited once per distinct request id, the person edit succeeds or conflicts only with another person's edit (409 on row version), and the rule never wins

## Deferred

Enforcing the AIF-12 draft hiding in a real assistant (AIF-14 not built); AI features of any kind for the pack. Ruling for Scott: none new (RR2 stands).
