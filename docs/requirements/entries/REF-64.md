---
id: REF-64
title: "Retention defaults as content, anchored on the source-retire date"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-64 (WOM-49; D10, D10a; PLT-23; S84 84.106(l); S82 82.157(l), 82.166(m); S84 84.108(i)); grounding G5 (REF-64), G4 (REF-58); Run 14 Addendum RR22, RR30 (K3)"
tag: PARTIAL
decisions: ["RR22", "RR30", "RR4", "D10", "D10a", "FL6", "FL36"]
owner-overlap: "REF-58 (retirement record writes source_retire_date, R5), REF-09 and REF-15 (transaction and cylinder tables, R2), REF-65 (closed records), REF-66 (packet retention section), K3 (CS13-23), Fleet FLT-21/22 (same engine)"
screens: ["Appliance detail retention panel", "Retention admin (existing)", "Records banner (existing)"]
components: ["RetentionAnchors (asset.attribute:<code>)", "RetentionSlotPass (app.asset target)", "RetentionStamper (K3)", "retention_policies pack content", "attribute source_retire_date", "system-seed record_types (qualification_status_history)"]
---

# REF-64 - Retention defaults as content, anchored on the source-retire date

## Requirement

**Retention.** Pack defaults, as content with citations: records at least three years; the appliance record of owner, address, full charge and method, range, revisions and installation date until three years after the appliance is retired. The retired anchor is the source-retire date (REF-58). Default after expiry is keep (D10a). Legal hold applies. No user delete inside the period. The source says "at least", so the default is a minimum and the customer may set longer. An appliance retired 10 May 2027 shows retention until 10 May 2030 (36 calendar months) for its appliance-level record; a transaction dated 1 March 2027 shows 1 March 2030; deleting either is refused.

Priority (F5 file): Must (Pack-1)

Source (F5 file): WOM-49; D10, D10a; PLT-23; S84 84.106(l); S82 82.157(l), 82.166(m); SME:CL, WF

Open question (F5 file): State or local rules may require longer: counsel (Q20)

## Grounding

Tag: PARTIAL. Engine, two clocks, floor and hold are REUSE; the source-retire anchor and an asset slot-pass target are additive.

- Policies as pack content: `retention_policies[]` handler (`RetentionPoliciesPackHandler.cs:19-60`): slot 1 or 2, period, basis, citation, floor, class filter, anchor kind; regulation basis must state a floor, a period below it is refused (`PeriodBelowFloorCode`); lowering a later floor needs acknowledgment (`retention.acknowledge_floor`).
- Two-slot pass (`RetentionSlots.cs:19-33`): the effective end is the longest slot end and becomes `retain_until` ONLY when every applicable slot is anchored (an appliance in service is "no end date", never eligible), and only grows. Pass targets today: pack record, work order, inspection record, inspection instance. Existing anchors: `closed`, `created`, `pack_record.closed`, `pack_record.signed`, `asset.retired`, `asset.disposed`, `permit.cancelled`, `qualification.ended`, `pack_record.field:<code>`.
- F5-REF-64-1: `asset.retired` is `Asset.RetiredAt`, which `ReactivateAsync` clears (`AssetService.Status.cs` about :297); the source-retire date must be its own stored date (RR22): attribute `source_retire_date`, never `RetiredAt`.
- F5-REF-64-3: add anchor `asset.attribute:<code>` (Run 9 attribute history reader as in `PackRecordSnapshots.cs:75-84`), with relation pairing; add an `app.asset` slot-pass target for class-filtered policies.
- Fleet pattern: slot 1 own event, slot 2 linked asset event (`fleet.pack.json:3249-3276`). Deviation from the F5 sentence: transactions and event records carry slot 1 only (their own date plus 36 months); a slot 2 on an appliance in service would show "no end date" and break the 1 March 2030 acceptance. The appliance-level record carries "until three years after retire" and so do the two record types that revise appliance facts (spec 3.2). Counsel Q20 and Q-R6-4.
- K3 (CS13-23, shared): the close-time stamper must not stamp an end date while an applicable slot policy is unanchored.

## Design

- Content table (spec 3.2): slot 1, 36 months, floor 36 months, `basis: regulation`, citation property only ("S84 84.106(l); S82 82.157(l); S84 84.108(i); S82 82.166(m) (unverified)"). Appliance-level: record type `asset`, class filter `refrigerant_appliance`, anchor `asset.attribute:source_retire_date`. Transactions and cylinder events: own `created`, stamped with the transaction's `occurred_at` date (the posting service passes it, R2). Pack records: `pack_record.closed`. Retirement record: `pack_record.field:circuit_unusable_date`, plus slot 2 for it and for `refrigerant_retrofit` via `pack_record.asset`. Leak work orders: class-filtered, `closed`.
- Month arithmetic is calendar months on the site-local anchor date (29 Feb 2028 plus 36 months is 28 Feb 2031).
- `source_retire_date` is a protected, person-only attribute (one addition to the RR2 list). The retirement record flow (R5) writes it as a person's act; a person may also set or correct it through the attribute API (`assets.edit` and `refrigerant.edit`); a correction later moves the stamp later, an earlier correction leaves the stamp.
- No user delete: pack-own tables have no DELETE grant and no delete route; the existing retention purge and delete paths refuse inside the period or with an unanchored slot; purge is unsupported (keep).
- Audit: `records.retentionstamp.anchored` (existing); no new event. No table; record type `qualification_status_history` is registered (REF-59).
- RS isolation: the anchor reader runs under RLS in the organization's unit of work; slot stamps are per organization.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): "at least three years" is a floor; the screen must show the end date as the earliest the record could go, not as a promise it will be removed [INF].
- Counsel lens: state and local rules may be longer; the customer's longer period must win over the pack default [INF, U].

## Acceptance

### REF-64-AC1: appliance retired 10 May 2027 shows retention until 10 May 2030 (source acceptance)
- **Given** appliance RA-114 of class `refrigerant_appliance` with the pack content applied, and Hannah Pruitt (`assets.edit`, `refrigerant.edit`)
- **When** Hannah sets attribute `source_retire_date` to 2027-05-10 and the slot pass runs
- **Then** the appliance record shows one `records.retentionstamp.anchored` with anchor `asset.attribute:source_retire_date`, anchor date 2027-05-10 and retain-until 2030-05-10; before the date is set the panel shows "no end date"

### REF-64-AC2: a transaction dated 1 March 2027 shows 1 March 2030; delete is refused (source acceptance)
- **Given** a refrigerant transaction on RA-114 with occurred-at 2027-03-01 posted the same day
- **When** the retention view is read, and a delete is attempted by the API, by SQL as the application role, and by the retention purge
- **Then** retain-until is 2030-03-01; the API has no delete route (404 or 405), the SQL delete is refused by the grant and the reject trigger, and the purge is refused with the existing retention refusal; the appliance record delete is refused the same way

### REF-64-AC3: a late entry counts from when the work happened
- **Given** a transaction with occurred-at 2027-03-01 entered on 2027-06-04 with a late reason
- **When** the retention view is read
- **Then** retain-until is 2030-03-01 (not 2030-06-04), and the retention stamp is anchored once

### REF-64-AC4: reactivation keeps the anchor; corrections move it later only
- **Given** RA-114 retired on 2027-05-10 with `source_retire_date` 2027-05-10 and then reactivated (`RetiredAt` cleared)
- **When** the slot pass runs, and later Hannah corrects `source_retire_date` to 2027-06-20 and then to 2027-04-01
- **Then** the anchor stays 2027-05-10 after reactivation (retain-until 2030-05-10), moves to 2027-06-20 (2030-06-20) on the first correction, and stays 2030-06-20 after the earlier correction (the stamp only grows); both moves write `records.retentionstamp.anchored`

### REF-64-AC5: slot 2 and the unanchored slot (K3)
- **Given** a `refrigerant_retrofit` record closed on 2027-02-01 on RA-114 (still in service), and a leak work order WO-3301 closed on 2027-02-02
- **When** the pass runs and then Hannah sets `source_retire_date` 2028-02-29
- **Then** both show "no end date" and are never eligible while the date is missing (K3 for the work order close-time path), and after the date is set the retrofit record shows retain-until 2031-02-28 (slot 1 would end 2030-02-01; the longer wins) and WO-3301 shows 2030-02-02; the Fleet FLT-21 and FLT-22 cases give the same results as before

### REF-64-AC6: floor, customer period and legal hold
- **Given** the shipped 36-month floor, an Alpha administrator, and a legal hold on RA-114
- **When** the administrator sets an organization period of 12 months for `refrigerant_transaction`, then 48 months, and 2030-03-02 passes for the 2027-03-01 transaction
- **Then** 12 months is refused 422 `period_below_floor` (unless acknowledged as built), 48 months is accepted and the end becomes 2031-03-01, and after the end date the transaction is eligible but kept (default keep, purge unsupported) and, with the hold, not eligible at all

> Amended 2026-11-26 (Developer decision F1455, RS, for the Orchestrator and Scott): `refrigerant_transaction` follows the appliance asset's retention, and an organization period is set on the type a record follows, never on a following type (as built). The periods of this AC are set on the parent the transaction follows; a period proposed for `refrigerant_transaction` itself is refused 422 (recordTypeId). Disclosed deviation from the wording 'for `refrigerant_transaction`'.

### REF-64-AC7: other organization, replay and concurrency (cross-org)
- **Given** Alpha RA-114 and a Bravo administrator, and the slot pass run twice and by two workers
- **When** the Bravo administrator reads `GET /records/stamps?assetId=` for RA-114, and the pass runs five times and concurrently
- **Then** the read is 404 with the same body as an unknown id (negative control NC1: Alpha reads, 200; NC2: Bravo reads its own appliance, 200), exactly one stamp row exists per slot after all runs, and a failing audit writer rolls back the stamp and its event

## Deferred

The retirement record that writes `source_retire_date` and the retire guard (REF-58, R5); the per-site stamp read filter (K8, R7); counsel's answer on longer state rules (Q20) and on which other records must be held until three years after retire (Q-R6-4).
