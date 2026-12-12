---
id: FDA-16
title: "Hold for release, return to service, sanitation PM keeps running"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-16 (F2.3); grounding G4 (FDA-16); Addendum PD23"
tag: PARTIAL
decisions: ["PD23", "PD1", "WOM-47", "PMS-14", "D4"]
owner-overlap: "FDA-13 (the checklist is the return confirmation), FDA-17 (sanitation PM), FDA-05 (flag), FDA-31 (R7 scan banner)"
screens: ["assets/:id (status and return)", "pm/:id/edit (keep running tick)", "food/settings (help text)"]
components: ["flag class_config_fallback return_with_overdue and return_confirmation_template", "ReturnToServiceGate.ConfirmationsAsync (flag fallback read)", "PmGenerator keep-running (existing)", "OutOfServiceService (existing)"]
---

# FDA-16 - Hold for release, keep-running sanitation PM

## Requirement

Per asset class, the customer may hold a food-contact asset as out of service with reason "awaiting clean-and-release" while the work order is open, using the core out-of-service status (WOM-47); return to service needs the sign-off. Because the core suspends non-regulated PMs on out of service (PMS-14), a sanitation PM can be marked "keeps running while out of service". Acceptance (F2): a held asset shows the reason; its sanitation PM still generates work orders; return to service shows overdue regulated items (PD1). Priority: Should (Pack-1). Core gap CG10 is refuted (built, PEN-12).

## Grounding

Tag: PARTIAL. Source: G4 FDA-16, re-verified.

- Keep-running is built: `PmGenerator` suspends only a non-regulated PM without the option (`Scheduling/PmGenerator.cs:191-208`); default false; refused on a regulated PM, which already keeps running (`Scheduling/PmScheduleSupport.cs:81-86`).
- Hold: out of service with a reason from the tenant list, an episode, and return only with the sign-off (409 `signoff_required`, `Assets/AssetService.WorkOrderDowntime.cs`); overdue regulated items on return read the class `pack_config` or the flag fallback (`Assets/EquipmentR12.cs:301-325`, `Assets/ClassConfigFallback.cs:1-70`); `return_confirmation_template` is read from the CLASS item only (`EquipmentR12.cs:501-503`).
- No automatic hold exists on work order start; the status is a person's decision. The tenant out-of-service reason list is not provisioned by a pack.

## Design

- No automatic status change (PD23): a person records the hold with the tenant reason "Awaiting clean-and-release"; the Food settings help names that text.
- Flag data: the food-contact-surface flag item carries `class_config_fallback.return_with_overdue` (warn with a reason, no block flag) and `return_confirmation_template "food.clean_release"`. Seam extension: `ReturnToServiceGate.ConfirmationsAsync` takes the asset id and, when the class item names none, reads the flag fallback key, so the clean-and-release checklist is the sign-off confirmation of the downtime order.
- Keep-running stays an opt-in tick on the sanitation PM; the default-on alternative (Marcus) is a ruling for Scott.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): a line down for changeover must not make the cleaning task vanish; wants keep-running on by default [SME]. Safety lens (Walter Fontaine persona): only for PMs the customer marks regulated-style [SME]. Working default: opt-in.

## Acceptance

### FDA-16-AC1: a held asset shows its reason and a ticked sanitation PM keeps generating
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, FILL-04 flagged, two sanitation PMs on FILL-04 (A ticked keep-running, B unticked), and Dana Ortiz
- **When** Dana puts FILL-04 out of service with the reason "Awaiting clean-and-release" and the PM engine runs on the next due date of both
- **Then** the asset shows the reason, PM A generates its work order, PM B is suspended with cause `asset_out_of_service`; a regulated sanitation PM on the same asset also keeps generating

### FDA-16-AC2: return needs the sign-off and shows overdue regulated items (negative control)
- **Given** FILL-04 held out of service with an open downtime order, one overdue regulated item, and Tomas Reyes
- **When** Tomas tries to return the asset to service without the sign-off, then with it but without a reason for the overdue item, then with both
- **Then** the first is 409 `signoff_required`, the second asks for a reason of the configured length (409 `overdue_regulated_reason_required`), the third succeeds and writes the warned-return event; an open official order would block the return outright (409 `official_order_open`)

### FDA-16-AC3: tenant isolation with a control
- **Given** Alpha's held FILL-04, Nadia Cole (administrator of Bravo) and Ravi Menon (Alpha, Plant 2 only)
- **When** each reads the asset status and tries to change the Alpha PM's keep-running option
- **Then** both get 404 with the same body and nothing changes; the flag fallback is read from the asset's own site content only; control: Priya Nair (Plant 1, scheduling.edit) changes the option, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA16_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
