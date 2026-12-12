---
id: FLT-28
title: "Certification of repair or repair unnecessary, with preconditions"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-28 (F4-D); grounding G2 (FLT-28); FG5 (stale: built as PEN-28)"
tag: PARTIAL
decisions: ["FLD1", "FLD6", "Addendum FL12", "Addendum FL3", "PEN-28", "PEN-37", "PEN-26", "Run 12 S27"]
owner-overlap: "FLT-27, FLT-29 (safeguards), FLT-30 (hold), FLT-57 (permission, R1), FLT-58 (addenda, R5), WOM-28, WOM-29, WOM-47, WOM-52, D2a"
screens: ["Certify DVIR (new thin shop screen)"]
components: []
---

# FLT-28 - Certification of repair or "repair unnecessary"

## Requirement

**Certification of repair or "repair unnecessary".** For every DVIR that lists a defect, an authorized person records, for each defect or for the report as a whole, one of two outcomes: **repaired** (linked to a work order that has reached Completed with the verification level its type requires) or **repair unnecessary** (a reason in words is required). The record stores certifier, time and meaning, and links to the report. It must exist **before the vehicle is operated again** (FLT-30). The certification is a regulated record: closed means addenda only (FLT-58). The certifier needs the pack permission "certify DVIR" (FLT-57). Where the vehicle is flagged safety-critical (AST-11), the certifier is not the person who did the repair, or is an approver role (D2a); for low-risk vehicles the repairing technician may certify with a recorded reason. Extension point: WOM-52 (certification building block, **CORE GAP FG5**), WOM-28, WOM-29, WOM-47. **Acceptance:** Given a DVIR with one open defect and a linked work order not yet completed, when a user tries to certify "repaired", then it is refused; and certifying "repair unnecessary" without a reason is refused.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(3)(i), (ii); CORE WOM-28, WOM-29, WOM-47, WOM-52, D2a; SME:TB, WF

Open question (F4 file): Who counts as "the motor carrier or its agent" for certifying? (counsel)

## Grounding

Tag: PARTIAL. REUSE: the certification record (PEN-28), its signature, append-only correction, the hold clear rule (PEN-37). NET-NEW: precondition "linked work order Completed", reason only where the type data says, the certify DVIR permission, certify-and-clear in one step, per-defect outcome through one hold per defect.

- `CertificationService.CreateAsync` (`RecordSigning.cs:1020`): needs `pack_records.sign` at the subject site (`:1032`); type from config list via manifest `certification_types` (`PackContentMaterializer.cs:82`); outcome in `certified|repair_unnecessary|not_certified` (`:1042`); reason 3 to 2000 characters (`:1044`); supersede chain (`:1046-1060`); signature meaning = outcome (`:1100-1110`); events `records.certification.recorded`, `records.signature.signed` (`:1113-1126`). Outcomes and subject types: `SigningContracts.cs:117-124`; table `app.certification` M095:286, supersede index M098.
- Hold clearing: `HoldService.ClearAsync` (`Holds.cs:166`) accepts an effective certification with outcome certified or repair unnecessary (`PassingOutcomes` `:28`); rule from `status_clearance_rules` (`PackContentMaterializer.cs:228-250`); no rule: restore clears at once (`:171-177`); error `hold_clearance_certification_required` 409.
- Verification and return to service are in the work-order closeout (`CloseoutOutOfService.ReturnToServiceAsync`, D2a); `IReturnToServiceGate` is for out-of-service and idle assets, not holds (`EquipmentR12Contracts.cs`).
- Doers of a work order: `WorkOrderReturnFacts.Doers` (`EquipmentR12Contracts.cs`).

Findings:
- F4-FLT-28-a: "a reason in words is required [for repair unnecessary]": the core requires a 3 to 2000 character reason on EVERY outcome including `certified` (`RecordSigning.cs:1044`, "Say what was found"). Ruling FL12: reason required for `repair_unnecessary` only, by type data.
- F4-FLT-28-b: "links to the report": the certification subject is the hold, asset or pack record (`SigningContracts.cs:124`), not a defect line; per-defect certification is one certification per defect hold (FLT-30).
- F4-FLT-28-c: "linked to a work order that has reached Completed with the verification level its type requires": nothing enforces it (no check in `CertificationService`); new code.
- F4-FLT-28-d: "the pack permission certify DVIR (FLT-57)": the core verb is `pack_records.sign` (plus `assets.approve` to clear); the Fleet role template of FLT-57 (R1) carries the permission per site.
- F4-FLT-28-e: the outcome name `certified` is shown as "Repaired" on Fleet screens; the outcome list is not changed.

## Design

- Pack data: `certification_types` item `dvir_repair` (outcomes `certified` shown "Repaired", `repair_unnecessary`, `not_certified`; `reason_required_outcomes: ["repair_unnecessary"]`; `requires_completed_work_order_for: ["certified"]`; `irreversible: true`); `status_clearance_rules` item `{record_type: hold, status_code: cleared, certification_type: dvir_repair, template_code: dvir_defect, allow_override: false, clear_on_certification: true}`; hold reason list entry `dvir_defect`.
- Core glue (generic, additive, no Fleet branch): interface `ICertificationPolicy` resolved by certification type code, called by `CertificationService.CreateAsync` before it writes; types without a registered policy behave as today (reason on every outcome). `DvirCertificationPolicy` (Fleet code, keyed by type code `dvir_repair`) enforces: reason only for `repair_unnecessary` (3 to 2000 characters, else 422 `reason_required`); for `certified`, every work order linked to the defect (or the report in per-report mode) must be Completed, which by WOM-29 already means verified at the level its type requires (else 409 `certification_work_order_not_completed` naming the order and its status); the certifier holds the certifier permission at the report's site (else 403); separation (FLT-29).
- Clear-on-certification: `clear_on_certification` makes the same transaction call the hold clear path internally (the restore step and `assets.edit` are skipped for a rule that sets it), so the certification record itself lifts the hold; `allow_override: false` stays. The existing two-call path (restore, then clear with a certification id) keeps working and still needs the certification.
- Route: `POST /fleet/dvir/{id}/certifications` (permission `pack_records.sign` at the site, plus the certifier permission): `{ scope: "defect"|"report", defectEntryIds?, outcome, reason?, workOrderId?, signature }`. `scope: report` writes one certification per open defect hold of the report in one transaction (same outcome, reason and signature). The certifier's signature is the simple record signature with meaning = outcome (own ceremony). Each defect entry changes status to `repaired` or `repair_unnecessary` (not for `not_certified`, which leaves the hold and writes the certification).
- Irreversible: a fleet certification cannot be superseded (409 `certification_irreversible`); a wrong one is corrected by dated addendum on the DVIR with a reason (FLT-58); the original stays; a person may place a new hold (assets.edit) if the vehicle must be held again.
- Migration (additive, new, number assigned at build): `app.certification.linked_work_order_id uuid null` (the order relied on). Audit (same transaction): existing `records.certification.recorded`, `records.signature.signed`, `assets.hold.cleared`; new `fleet.defect.certified` (outcome, defect entry, certifier, work order, group) and refusals `fleet.dvir.certification_refused` (reason code: work_order_not_completed, reason_required, separation, no_permission). Retention: `certification` (existing regulated core type, keep per retention defaults). RS: signatures, audit, roles, "repair unnecessary" safeguards.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: "adjusted" on a work order is not a certification; the truck stays held until someone with authority says so and the record shows who [INF].
- Walter Fontaine [SME]: the reason words are the evidence for "repair unnecessary"; "ok" is not a reason, but the product checks only presence and length, never adequacy [INF].

## Acceptance

### FLT-28-AC1: repaired is refused while the work order is not completed (source acceptance)
- **Given** a signed DVIR on T-114 with one open defect, hold H-1 active, linked work order WO-2027-0311 in status In progress, certifier Sofia Lindqvist holding the certifier permission at Depot North
- **When** on 2027-03-08 at 20:15 Sofia posts a certification `outcome certified` with the work order
- **Then** the answer is 409 `certification_work_order_not_completed` naming WO-2027-0311 and its status, no certification row is written, the hold stays active, and `fleet.dvir.certification_refused` is audited

### FLT-28-AC2: repair unnecessary needs a reason (negative)
- **Given** the same defect and hold
- **When** Sofia posts `repair_unnecessary` with an empty reason, then with reason "Marker lamp lens cover only; bulb and wiring checked, lamp works"
- **Then** the first is 422 `reason_required` and writes nothing, the second writes one certification, the defect entry becomes `repair_unnecessary`, and the hold is cleared in the same transaction

### FLT-28-AC3: repaired with a completed order clears the hold
- **Given** WO-2027-0311 reached Completed on 2027-03-09 at 14:30 with the verification its type requires
- **When** Sofia posts `certified` (shown "Repaired") for the defect
- **Then** the certification is stored with certifier, server time, meaning and the work order, the defect entry is `repaired`, hold H-1 is `cleared` by the certification (`clear_certification_id` set), and `records.certification.recorded` and `assets.hold.cleared` are written in the same transaction

### FLT-28-AC4: only the certifier permission at the site, no reversal
- **Given** technician Ravi Menon without the certifier permission, and Sofia with it at Depot South only
- **When** each posts a certification for Depot North's report, and later Sofia (with the permission at Depot North) tries to post a superseding certification to reverse a clearing
- **Then** both first posts are 403, nothing is written, and the reversal is refused 409 `certification_irreversible`; the only correction is an addendum with a reason

### FLT-28-AC5: isolation with negative control
- **Given** Alpha's hold and a certifier of organization Bravo, and an Alpha certifier at Depot South only
- **When** each posts a certification for Alpha's Depot North report
- **Then** both get 404 with the unknown-id body, no certification row exists; negative control NC1 (Sofia at Depot North posts, 201) and NC2 (Sofia reads the report and sees the hold cleared)

### FLT-28-AC6: report scope and concurrency
- **Given** a report with two defects and two active holds
- **When** Sofia certifies the report as a whole, and at the same moment Tomasz Kowal posts a certification for the first defect
- **Then** exactly one certification per hold exists, the loser gets 409 `hold_already_cleared`, and no hold is left half-cleared (one transaction per request)
