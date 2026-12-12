---
id: WOM-49
title: "Retention setting per record type with legal hold; no user delete inside retention"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-49; cmms-business-requirements.md line 126; Architecture Addendum v1 D17, D18; round R6"
parent: "WOM-30 (resolved by WOM-49); PLT-23 (platform retention). Open-question cell: D10a approved as default keep."
decisions: ["D10", "D10a", "D17", "D18", "CG-11", "CG-12"]
owner-overlap: "WOM-49 owns registering the Run 3 record types and enforcing no delete and legal hold on them; the Retention module (PLT-23) owns the engine; PEN-13 and PEN-16 own the registry flag and anchor shape"
screens: ["scr-wom-detail"]
components: []
---

# WOM-49 - Retention and legal hold

## Requirement

Source row text (grounding_B1.md, WOM-49): "Retention setting per record type with legal hold. No user delete action on records inside their retention period. Default after retention expires is keep; purge only by an explicit customer policy (D10, D10a). Defaults seen in the sources: canceled confined-space permit 1 year; driver vehicle inspection report 3 months; periodic vehicle inspection report 14 months; vehicle maintenance records 1 year plus 6 months after the vehicle leaves control; food safety records 2 years; refrigerant leak repair records 3 years." Priority Must, phase 1a, evidence REG 1910.146(e)(6), 396.11(a)(4), 396.21(b)(1), 396.3(c), 117.315(a), 82.166(m); CMP. Those periods are source examples, not defaults built in Run 3; no legal conclusion is drawn.

Reuse status: REUSE the Retention module (`Wrenchwell.Modules.Retention`; record types as rows in `rules.record_type` seeded in `Wrenchwell.Data/Seed/system-seed.json`, for example `custody_record` follows the asset and `file` has purge false; catalog tags in `Wrenchwell.Data/HandWritten/SchemaCatalogExtras.cs:19-20`; purge policy flow draft, approved, executed with the status tracker). REUSE `DeleteGuardMiddleware` (`Api/Infrastructure/DeleteGuard.cs:17`) and `platform.tg_reject_delete`. NET-NEW: record type entries for work_request, work_order, comment, signature, addendum, time_entry and checklist records, each with a `regulated` flag (PEN-13) and anchor event (PEN-16: own-event evaluation only, for example closed, completed, declined); a legal hold that blocks purge for held records.

Decision (Addendum D17, D18, RS retention): no user delete action exists for any request or work order record from R1; default after retention is keep; purge happens only through the retention engine under an explicit approved customer policy. Spam requests purge after 30 days by default through the engine only, audit rows kept. Anchors that need other-record events (vehicle leaves control, CG-12) are not evaluated in Run 3. Audit rows outlive the record (CG-11).

Screens: the retention and legal hold settings live on existing admin retention screens; scr-wom-detail shows a 'Retention: held' or 'Retention: kept' banner and no delete control. Permission area: work_orders (administer) plus the existing retention permissions. Audit events: retention events from the existing module; a work order legal-hold event is not added because legal hold is a retention concept.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Terrence Boudreaux [SME]: retention anchors differ (vehicle leaves control plus 6 months, CG-12) [V grounding_B1 WOM-49].
- Walter Fontaine [SME]: audit rows must outlive the record (CG-11) [V grounding_B1].
- Priya Nair [INF]: a legal hold applies to the record and its attachments and comments.
- Counsel decides applicability of any listed period [SME]; nothing here claims a legal retention duty.
- Whether a hold set on an organization-wide record type needs a second approver is [U].

## Acceptance

### WOM-49-AC1: No delete inside retention

- **Given** a work order, request and comment inside their retention period
- **When** a user (including an Administrator) looks for or calls a delete
- **Then** no delete action exists in the UI, the API refuses DELETE, a direct database delete is rejected by the trigger, and the refusal is not silent

### WOM-49-AC2: Legal hold blocks purge

- **Given** a record type with a purge policy and a legal hold on one order
- **When** the retention period expires and the purge job runs
- **Then** the held order and its comments and attachments stay, unheld records follow the approved policy, and the hold is audited by the retention module

### WOM-49-AC3: Default is keep (SME edge)

- **Given** a record type whose retention has expired and no approved purge policy
- **When** time passes
- **Then** the record is kept, and a vehicle-style anchor that depends on another record's event is shown as 'not evaluated' rather than guessed

### WOM-49-AC4: Permission and isolation (negative)

- **Given** a user without retention administration, a Read-only/Auditor, and a user of organization B
- **When** each tries to change a retention setting or place a hold
- **Then** the first two are refused (403), organization B gets 404 and cannot see or affect another organization's settings, and the setting change by an administrator is audited

### WOM-49-AC5: Phone, 320 px

- **Given** an administrator on a 320 px screen
- **When** they open an order's retention banner
- **Then** the banner and hold state render without sideways scroll, no delete control exists, and a failed hold save shows 'Not saved' with Retry

## Out of scope here

Retention anchors needing other records (CG-12), cross-record purge cascades, any legal period as a built-in default, export of held records.

## Open questions

- Which of the example periods the customer wants as a seed policy (counsel flag, not built).

## Test notes

backend: record type registration, hold blocks purge, default keep. api: DELETE refused, 403/404. structural: every new table has no DELETE grant. isolation: retention rows per organization.

## Run 9 wording amendment (AM-11)

Amended text (AM-11, Run 9; docs/requirements/run9-amendment-log.md): "**Retention anchors:** the retention period can start from a named event on the same or a linked record (signed, closed, disposal date, end of a role, use discontinued, or the later of two) (PEN-16). **Source floor:** pack content can carry a minimum retention from its source; a shorter customer setting needs a recorded acknowledgment (who, why, when) and applies only to records stamped after it, never lowering a stamp already written (PEN-15). **Audit rows are kept at least as long as the longest-retained record they cover.**"

Amended by AM-11 (Run 9); built by PEN-15 and PEN-16.
