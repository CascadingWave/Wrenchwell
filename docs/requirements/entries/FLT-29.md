---
id: FLT-29
title: "Safeguards on repair unnecessary: separation, second person, irreversibility, counts"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-29 (F4-D); grounding G2 (FLT-29); FG9 (partly stale: PEN-26); section 6 disagreement 5"
tag: PARTIAL
decisions: ["FLD6", "Addendum FL12", "Addendum FL3", "PEN-26", "PD3", "D2a", "PLT-17", "Run 12 S27"]
owner-overlap: "FLT-27 (review-first groups), FLT-28, FLT-58 (addenda, R5), PEN-26 (separation sets), RPT-18 (reports), PLT-16, PLT-17"
screens: ["Fleet report: repair unnecessary by certifier (existing report screen, new report definition)"]
components: []
---

# FLT-29 - Safeguards on "repair unnecessary"

## Requirement

**Safeguards on "repair unnecessary".** (1) A setting requires a second person (not the reporting driver and not the first certifier) for defects in the "review first" groups (FLT-27); default on. (2) The reporting driver cannot certify their own report; a recorded small-fleet exception is allowed, as PD3 allows for one-person shifts. (3) A certification cannot be reversed; a wrong one is corrected by addendum that keeps the original (FLT-58). (4) A report shows the count of "repair unnecessary" certifications per certifier and per defect group, for the fleet manager. Extension point: PLT-17, PLT-16, RPT-18. **CORE GAP FG9** (no generic "this user cannot sign if in set X" rule).

Priority (F4 file): Should (Pack-1)

Source (F4 file): CORE D2a, PD3, PLT-17; SME:TB, WF; INF (the source does not say who may certify)

Open question (F4 file): Is a second person realistic for a 5-truck fleet? (fleet person)

## Grounding

Tag: PARTIAL. REUSE: separation sets for record signature slots (PEN-26), the override with a reason and notice, the doers set for return to service, certification append-only correction, the report-definition handler. NET-NEW: separation for certifications, a doers set for the linked work order, a two-certifier clearing rule, the small-fleet exception as a setting, the count report.

- Slot separation: closed set `performer`, `earlier_signer`, `procedure_user`, `record_creator` (`SigningContracts.cs:93-101`), evaluated at `RecordSigning.cs:415-448`; `allow_override` with a reason of 10 or more characters (`:296-316`, `OverrideMin` `:1249`); audit `records.separation.overridden`.
- Certification path: no separation check at all in `CertificationService.CreateAsync` (`RecordSigning.cs:1020-1115`; guards are person, site view, sign right, type, outcome, reason, supersede).
- Doers set: `WorkOrderReturnFacts.Doers` (`EquipmentR12Contracts.cs`), built from step recorders, time entries and assignees.
- Correction by addendum: certification supersede chain (`RecordSigning.cs:1046-1060`), `pack_record_addendum` (M089:117).
- Report handler: `report_definitions` (`PackReportingHandlers.cs:71`); no count report exists.

Findings:
- F4-FLT-29-a: "CORE GAP FG9: no generic rule": a data-driven rule exists for record slots; the gap that remains is applying it to certifications (`RecordSigning.cs:1020-1115`).
- F4-FLT-29-b: "second person, not the reporting driver and not the first certifier": `record_creator` and `earlier_signer` fit only when certifications are slots of the DVIR record; here each is an `app.certification` on a hold, so the sets are extended for certifications.
- F4-FLT-29-c: "recorded small-fleet exception as PD3": PD3 is the verifier remote rule for one-person shifts; the built analogue is `allow_override` with a reason and a supervisor notice.
- F4-FLT-29-d: FLD6 says the reporting driver "never" certifies their own report while FLT-29(2) also allows a recorded small-fleet exception. Reading used (working default, ruling for Owner to confirm): the reporting driver is never allowed (no override); the small-fleet exception applies to the second-person rule (1) and, on low-risk vehicles, to the repairing technician certifying (FLT-28).

## Design

- Core glue (generic, additive): the closed separation set list gains three sets for certification policies: `reporting_user` (the creator of the subject record), `work_order_doers` (WorkOrderReturnFacts.Doers of the linked orders), `earlier_certifier` (users with an effective certification on the same subject). `DvirCertificationPolicy` (type code `dvir_repair`, see FLT-28) evaluates, in this order:
  1. `reporting_user`: the reporting driver never certifies their own report (403 `certification_separation`, no override).
  2. `work_order_doers` on a safety-critical vehicle (class SafetyCritical, AST-11): refused unless the certifier holds an approver role (D2a, `assets.approve` and the certifier permission); on a low-risk vehicle the doer may certify with a recorded reason of 10 or more characters and a supervisor notice (event `records.separation.overridden`).
  3. second person: for a `repair_unnecessary` on a defect in a review-first group, when site setting `fleet.dvir.second_certifier_review_first` is true (default true) the hold clears only when two effective `repair_unnecessary` certifications by two different people exist, neither the reporting driver (additive clearance-rule key `distinct_certifiers`, read from the policy, not a pack id branch in core). After the first one the defect shows "awaiting second certifier" and the hold stays active.
  4. small-fleet exception: site setting `fleet.dvir.small_fleet_exception` (default false; table `pack_site_setting`, approved by a second administrator, FLT-25 path, reason logged) lets one certifier alone clear a review-first `repair_unnecessary` with an override reason of 10 or more characters; it writes `records.separation.overridden`, notifies the fleet manager through `notification_types` and counts in the report.
- A `repaired` outcome is evidenced by the Completed work order and needs no second person; it is still subject to rules 1 and 2.
- Irreversibility: see FLT-28 (`certification_irreversible`); correction is an addendum with a reason (FLT-58, R5 verifies end to end); the original stays.
- Count report: `report_definitions` item `fleet_repair_unnecessary_by_certifier` over a new code-held report source `certification_outcomes` (additive to the report whitelist): columns certifier, defect group, count, first and last date, with filters site and date range; permission `reports.view` plus the site scope; no personal data beyond the certifier's display name; thin screen is the existing reports screen. Dashboard tile is R4.
- Audit (same transaction): `fleet.defect.certified` (flags separation sets evaluated and override), `records.separation.overridden` (existing), `fleet.dvir.certification_refused` (reason `separation`). RS: signatures, roles, audit, "repair unnecessary" safeguards.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a second person for the groups that can kill someone is the control an auditor looks for; the exception must leave a mark [INF].
- Rosalie Thibodeaux [SME]: a five-truck shop has one mechanic; if the second person is impossible the shop will borrow a login, so the exception is recorded, not forbidden [INF].

## Acceptance

### FLT-29-AC1: second person for review-first groups (source item 1)
- **Given** `fleet.dvir.second_certifier_review_first` true at Depot North, a defect "service brake chamber air leak" (group service brakes, review first) reported by Jamal Reyes on 2027-03-08, certifiers Sofia Lindqvist and Tomasz Kowal
- **When** Sofia certifies `repair_unnecessary` with reason "Leak was a loose fitting, tightened, test holds 120 psi", then Tomasz certifies the same outcome with his own reason
- **Then** after Sofia's certification the hold stays active and the defect shows "awaiting second certifier"; after Tomasz's the hold is cleared; Sofia a second time on the same defect does not count as the second person (409 `certification_separation`)

### FLT-29-AC2: the reporting driver never certifies own report (negative, source item 2)
- **Given** Jamal Reyes also holds the certifier permission at Depot North (a one-person shift) and `small_fleet_exception` true
- **When** Jamal posts a certification on the report he signed
- **Then** the answer is 403 `certification_separation`, no row is written, the exception does not apply to the reporting driver, and `fleet.dvir.certification_refused` is audited

### FLT-29-AC3: safety-critical vehicle and the repairing technician
- **Given** T-114 flagged safety-critical, WO-2027-0311 whose steps were recorded by Ravi Menon, and Ravi holding the certifier permission but not an approver role
- **When** Ravi certifies `certified` on 2027-03-09, and then Sofia (approver role) certifies
- **Then** Ravi is refused 403 `certification_separation`; Sofia's certification succeeds; on a low-risk vehicle Ravi may certify with a reason of 10 or more characters, a supervisor notice and `records.separation.overridden`

### FLT-29-AC4: small-fleet exception is recorded, one person clears
- **Given** a five-truck depot with one certifier Sofia, `small_fleet_exception` approved true (reason "One shop person; decision 2027-03-01") by a second administrator
- **When** Sofia certifies `repair_unnecessary` on a review-first defect with override reason "Only certifier on site, checked with fleet manager by phone"
- **Then** the hold clears at once, `records.separation.overridden` is audited, Harriet Boyd (fleet manager) is notified, and the certification counts in the report with an exception mark

### FLT-29-AC5: irreversibility and addendum (source item 3)
- **Given** Sofia's wrong `repair_unnecessary` certification on 2027-03-08
- **When** she tries to supersede it with `not_certified`, and then adds a dated addendum "Certified in error; vehicle re-inspected" to the report
- **Then** the supersede is refused 409 `certification_irreversible`, the addendum is stored, the original certification row is unchanged and still readable, and the hold stays cleared

### FLT-29-AC6: count per certifier and group; isolation with negative control (source item 4)
- **Given** during March 2027 Sofia has 3 `repair_unnecessary` certifications in `tires` and 1 in `service brakes`, Tomasz 2 in `tires`, and an Alpha user at Depot South and a Bravo user
- **When** Harriet runs `fleet_repair_unnecessary_by_certifier` for Depot North, 2027-03-01 to 2027-03-31
- **Then** the rows read Sofia tires 3, Sofia service brakes 1, Tomasz tires 2; the Bravo user and the Depot South user get no rows (404 on the report run for another site); negative control NC1 (Harriet at Depot North sees 3 rows) and NC2 (Harriet exports the same rows, counts equal)
