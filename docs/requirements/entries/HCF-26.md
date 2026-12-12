---
id: HCF-26
title: "Prompt at the source of the shutdown: open an impairment record? (dismissible, never blocks)"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-26 (H-C); grounding G3 (HCF-26); Addendum HR13, HR17"
tag: PARTIAL
decisions: ["HR13", "HR17", "D4", "RS (dismissal reported)"]
owner-overlap: "HCF-19 (accept opens the record), HCF-11 (R1 class list), HCF-50 (R3: licensee classes fall back to the life-safety flag), HCF-47 (R3 wording)"
screens: ["work orders/:id (start)", "assets/:id (status change)", "healthcare/prompt-dismissals"]
components: ["pack_config.shutdown_prompt (ClassPackConfig.Parse addition)", "Prompts[] on WorkOrderView", "hook after start warnings and after status write", "POST /healthcare/prompts/accept", "POST /healthcare/prompts/dismiss", "record type hcf_impairment_prompt_dismissal", "IPackRowSource pack_hcf_prompt_dismissals"]
---

# HCF-26 - Prompt at the source of the shutdown

## Requirement

**Prompt at the source of the shutdown.** When a work order is started on a sprinkler system asset, or an asset in a life-safety class is set out of service, the product asks "open an impairment record?". The prompt can be dismissed with a reason; it never blocks the work (D4; no source says a work order may not start). Dismissals are reported. Acceptance (F6, implied): started work order on a sprinkler asset shows the prompt; dismiss needs a reason and is reported. Priority: Should (Pack-1). Source: WOM-47, WOM-27; inferred (the clock starts with the shutdown, not with the paperwork). Open question: who opens the impairment at a real hospital (engineering, safety or the nursing supervisor). Walter's variant (a dismissal notifies the life-safety officer) is configurable: `healthcare.prompt_dismiss_notify_roles`, empty by default.

## Grounding

Tag: PARTIAL. REUSE the start-warning channel and class `pack_config`; NET-NEW prompt, dismissal record and report.

- No generic prompt exists (not found by `prompt` in Modules.Work and Modules.Assets).
- Non-blocking precedent at start: `Work/WorkOrderService.cs:396` returns `ViewAsync(w) with { Warnings = startWarnings }`; `WorkOrderView.Warnings` (`Work.Contracts/WorkOrderContracts.cs:120`).
- Class status confirmations BLOCK (422 `status_confirmation_required`, `Assets/AssetService.Status.cs:67-72`); shape `ClassStatusConfirmation` in `Assets.Contracts/ClassPackConfigContracts.cs:70-72`; `ClassPackConfig.Parse` refuses unknown keys (`:35-72`). Not reusable.
- Out-of-service audit `asset.status_changed` (`Assets/AssetService.Status.cs:168`); status route `POST /assets/{id}/status` (`Api/Endpoints/AssetEndpoints.cs:64`); work order transitions route (`Api/Endpoints/WorkOrderEndpoints.cs:112`).

## Design

- Additive class key `pack_config.shutdown_prompt {record_type: "hcf_impairment", on: ["work_order_start","out_of_service"]}` (parse addition only; other unknown keys still refused). Read for pack-provisioned classes; licensee-defined life-safety classes use the flag-keyed fallback (HR17).
- After the start-warnings step and after the status write, a hook answers `Prompts[]` (code `open_impairment`, asset, source) beside `Warnings` when the class names the event and no open impairment already covers the asset. A hook failure is logged and swallowed: it never blocks the order or the status change (D4).
- Accept: `POST /healthcare/prompts/accept` (`healthcare.create`) creates the impairment with `prompt_source` and `source_ref = prompt:<work order id>` (replay returns the same record); the start instant defaults to the time of the work order start, editable.
- Dismiss: `POST /healthcare/prompts/dismiss` with reason 10 to 500 chars creates a `hcf_impairment_prompt_dismissal` record (asset, work order or status event, reason, actor, time), audited `healthcare.prompt.dismissed`; notifies `healthcare.prompt_dismiss_notify_roles` when named. A dismissal never closes or changes the order or asset. Report `pack_hcf_prompt_dismissals`.
- The prompt shows once per start event; a later start shows it again.
- Person-only: a rule cannot dismiss or accept; no auto-assignment (D5).

## SME lens notes

AI persona lenses, not experts. Planner lens: a planner cannot force engineering to fill a form during an emergency, so Should and dismissible [SME]. Life-safety lens: a dismissed prompt for a sprinkler shutdown should be visible to the life-safety officer; configurable, not default [SME, F6 disagreement 2]. The Orchestrator ruled "dismissible, reported".

## Acceptance

### HCF-26-AC1: prompt on start, never blocks
- **Given** sprinkler asset SP-E3 with `pack_config.shutdown_prompt` and work order WO-5521 in status ready, and Dana Ortiz as the technician
- **When** Dana starts WO-5521 on 2027-06-15 08:02
- **Then** the order is started (status `in_progress`) and the view carries `Prompts[]` with code `open_impairment` for SP-E3, and when the prompt hook is made to throw, the order still starts with no prompt and the error is logged

### HCF-26-AC2: accept opens the impairment once
- **Given** the prompt of AC1
- **When** Dana accepts twice (a double tap) with start 08:00
- **Then** exactly one impairment record exists with `prompt_source` "work_order:<WO-5521 id>" and `source_ref` "prompt:<id>", the second call returns the same record, and the order is unchanged

### HCF-26-AC3: dismiss with a reason is recorded and reported
- **Given** the prompt for out-of-service of SP-E3 and `healthcare.prompt_dismiss_notify_roles` ["life_safety_officer"] with Ravi Menon holding it
- **When** Dana dismisses with reason "Valve closed for 5 minutes test, system fully on" and then once more with an empty reason
- **Then** the first creates one `hcf_impairment_prompt_dismissal` record, audits `healthcare.prompt.dismissed` and notifies Ravi; the second is refused 422 (reason 10 to 500); the dismissal appears in `pack_hcf_prompt_dismissals`; the asset status is unchanged by the dismissal

### HCF-26-AC4: no prompt when one is open; licensee class falls back to the flag
- **Given** an open impairment on SP-E3 and a licensee-defined class "Generator" whose assets carry the life-safety flag but no `pack_config`
- **When** SP-E3 is started again, and a generator is set out of service
- **Then** no prompt for SP-E3, and the generator shows the prompt through the flag-keyed fallback

### HCF-26-AC5: a rule cannot dismiss; foreign asset 404 (negative)
- **Given** an automation rule and Nadia Cole of Bravo
- **When** the rule posts a dismissal, and Nadia posts accept for Alpha's work order
- **Then** the rule is refused (403, audited), Nadia gets 404 with the same body as an unknown id, and no record is created; control: Dana (Alpha) accepts, 201

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
