---
id: SAF-61
title: "Crane deficiencies corrected first"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-61 (Must, Pack-1); CORE WOM-47, D2a; PEN-30"
tag: PARTIAL
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S9", "Run 12 Addendum S27", "D2a", "PEN-30", "PEN-43"]
owner-overlap: "SAF-58 (stays out), SAF-60 (return gate), SAF-59, SAF-09 (same warning pattern), WOM-47, WOM-13, WOM-48"
screens: []
components: []
---

# SAF-61 - Crane deficiencies corrected first

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-61 | **Crane deficiencies corrected first.** An unsafe condition found by an inspection sets the crane out of service (WOM-47) and the crane is not returned to service until a repair is recorded by a person on the "designated personnel" list and the sign-off follows D2a. After repairs, the return-to-service record includes a confirmation that guards are reinstalled, safety devices reactivated and maintenance equipment removed. | Must (Pack-1) | REG [V] 1910.179 adjustments and repairs paragraph (3)(i), and (ii) of the preceding maintenance paragraph (as numbered in the file); CORE WOM-47, D2a | Paragraph labels to confirm in the file |

## Grounding

Tag: PARTIAL (G4). REUSE: failed inspection creates a follow-up work order; out of service and return to service with sign-off and D2a; qualification requirement (block) at signing for designated personnel; the closeout checklist. NET-NEW: inspection-driven out of service, the designated-personnel check at the return-to-service signature, the three-item confirmation.

Evidence:
- Failed periodic inspection creates one corrective order: `InspectionService.cs:~455-468`; out of service is only a requested flag `OutOfServiceRequested` `:313`.
- Return to service: `CloseoutOutOfService.ReturnToServiceAsync` `:63-95` (permission check, person only, `EnsureSeparationAsync` unless low risk, signature `MeaningReturnedToService`).
- Designated-personnel requirements are checked at step signing (`SignatureService.cs:105`) and assignment, not found in `CloseoutOutOfService.cs`; `CheckSigningAsync` exists.
- Required steps and skip-with-reason on closeout checklists: PEN-43 entry, WOM-13.
- `on_fail` CHECK `M037:238`; `on_out_of_range` CHECK `M100:175`.

SAF findings (G4): F1 the designated list is a qualification type "designated person" plus requirement rows, enforced for step signatures and assignment but not at the return-to-service sign-off. F2 paragraph labels are unconfirmed in the source file (stays an owed check).

## Design

Inspection-driven out of service (S19): a checklist item or inspection finding on a crane-class template with `on_fail = out_of_service` (value added by SAF-57) or finding level `unsafe` calls the existing out-of-service service in the same transaction as the failed result and the follow-up work order, actor = the inspector (human), audit `assets.outofservice.set_by_check` (source `inspection`). `OutOfServiceRequested` on a periodic instance is honored at seal.

Designated personnel at return to service: `ReturnToServiceAsync` calls the existing `CheckSigningAsync` for the asset-class requirement (pack data: requirement row `asset_class`, qualification type "Designated person", `enforcement = block`, `check_at = signing`) for (a) the person recording the repair (the work order's repair step signer) and (b) the signer of the return. A missing qualification is refused 409 `qualification_required`. This is the only place the pack uses a block, and it is the requirement's own mode (data, not code).

Confirmation: closeout checklist template `ww_safety.crane_return_confirmation` (starter, review by your safety person) with three required, non-skippable items: "Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed". The gate (`IReturnToServiceGate`, SAF-60) refuses the return if any of the three is not passed: 409 `return_confirmation_incomplete` naming the item. Build verifies that "non-skippable" is available as a step flag on PEN-43 required steps; if only skip-with-reason exists, the gate treats a skipped confirmation as not passed.

Return signature remains D2a (a different person unless low risk) and person only (S27: the guard is extended, AI, rules and imports refused and audited). Audit: `assets.returntoservice.gate_passed` and `assets.returntoservice.refused` (new, shared with SAF-60), existing D2a events. Endpoints reused: return-to-service route (existing verb), `GET /assets/{id}/return-readiness`. Retention: existing records. Screens: none new.

RS: signatures, roles, audit.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the "designated" list is the employer's own; the product checks the record exists and says who was on it at the time.
- Rosalie Thibodeaux [SME]: three tick items at return are fine; they must be on the same screen as the sign-off, not a second form.

## Acceptance

### SAF-61-AC1: unsafe finding sets the crane out of service
- **Given** crane CR-07 in service and inspector Joseph Thibodeaux on a frequent-tier inspection
- **When** on 2027-05-04 at 09:30 America/Chicago he fails the item "Hoist brake" marked `out_of_service`
- **Then** CR-07 is out of service with reason "Failed inspection: Hoist brake", one follow-up work order exists, and `assets.outofservice.set_by_check` (source `inspection`) is written in the same transaction

### SAF-61-AC2: return refused without designated personnel (negative)
- **Given** the repair step signed by technician Mireille Landreneau who lacks the qualification "Designated person" for class overhead crane
- **When** the supervisor signs the return to service on 2027-05-06
- **Then** it is refused 409 `qualification_required` naming the repair signer; with a designated person recording the repair it proceeds

### SAF-61-AC3: confirmation items required
- **Given** the three-item confirmation with "Safety devices reactivated" not passed
- **When** the return is signed
- **Then** it is refused 409 `return_confirmation_incomplete` naming "Safety devices reactivated"; with all three passed and a second person signing (D2a) the status becomes in service and `assets.returntoservice.gate_passed` is written

### SAF-61-AC4: automation cannot sign the return (negative, S27)
- **Given** an AI service account and a rule
- **When** each tries to sign the return or record the repair
- **Then** both are refused with a named reason and audited with `actor_kind`; the crane stays out of service

### SAF-61-AC5: tenant isolation with negative control
- **Given** CR-07 of Alpha, a Bravo supervisor and an Alpha supervisor whose sites exclude the crane's site
- **When** each signs the return
- **Then** both get 404 with the same body as an unknown asset and no row is written; negative control NC1 is the in-site supervisor getting 409 for a missing confirmation, NC2 the in-site designated signer succeeding

### SAF-61-AC6: concurrent returns and idempotency
- **Given** two returns sent with `X-Client-Operation-Id` 0192f0ee-6100-7000-8000-000000000001 and a different key
- **When** they arrive together
- **Then** the repeated key returns the same result, exactly one status event and one gate row exist, and the other call gets 409 "already in service"

## Deferred

Paragraph labels in the source file stay to be confirmed (owed human check, S30).

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
