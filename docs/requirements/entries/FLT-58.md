---
id: FLT-58
title: "Regulated records take addenda only"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R5"
status: Resolved
source: "F4 file row FLT-58 (no FG id); grounding G4 (FLT-58)"
tag: REUSE
decisions: ["FL1", "FL3", "FL23", "FLD7", "Run 12 Addendum S5a"]
owner-overlap: "WOM-30 and WOM-31 (addenda), PD20, PLT-22 (audit), FLT-16 (identification snapshot), FLT-28, FLT-37, FLT-48, FLT-49 (the regulated records), SAF-71"
screens: []
components: []
---

# FLT-58 - Regulated records take addenda only

## Requirement

**Regulated records take addenda only.** A signed DVIR, a certification, a periodic inspection report, an out-of-service order and a roadside disposition are regulated records. After signing, a fix (for example a report filed against the wrong vehicle) is a dated addendum with a reason; the original stays; no reopen. Every change is audited with user, time, old and new value and source. Extension point: WOM-30, WOM-31, PLT-22.

Priority (F4 file): Must (Pack-1)

Source (F4 file): CORE WOM-30, WOM-31, PD20, PLT-22; SME:WF, TB

Open question (F4 file): none

## Grounding

Tag: REUSE, with one layout-design requirement (the vehicle must also be a layout field). REUSE: addendum table and service, lock on signing, no reopen, sealed-record refusal, audit with old and new. NET-NEW: data only (layout settings and the `vehicle` asset_ref field on each Fleet regulated layout) plus one small additive read helper (below).

- `app.pack_record_addendum` (M089:117-134; `kind` in field_change, note, calc_recompute; `field_code`, `old_value`, `new_value`, `reason` 3 to 1000 characters, `signature_id`); `Ret/PackRecordService.cs:729` (`AddAddendumAsync`; the field must be a layout field, `:750`); event `records.packaddendum.added` (`PackRecordContracts.cs:17`).
- Lock on signing: M114 (`M114_PackRecordLockLayouts.sql:3-20`): once `locked_at` is set, fields, title and `asset_id` never change (WW001 `ck_pack_record_locked`; service answers `409 record_locked`, message "This record is signed and locked. Add an addendum with a reason instead of editing it.": `PackRecordR12Contracts.cs:21-22`).
- No reopen of a closed regulated record: `PackRecordService.cs:233` (`record_sealed_regulated`); edits after seal refused and audited by `SealedRefusalAsync` (`PackRecordR12Support.cs:~250`).
- Every change audited with old and new: `AuditEntry(.., OldValue, NewValue, Reason)`; source and actor kind are in the audit row.
- Core equivalent for the WOM-50 inspection: `inspection_addendum` (M051:339; seed regulated, `system-seed.json:246`).

Spec-accuracy findings:
- F4-FLT-58 edge "a report filed against the wrong vehicle: addendum, never an edit": `pack_record.asset_id` never changes once locked and an addendum can only name a layout field (`PackRecordService.cs:750`). So the vehicle must ALSO be a layout field of kind `asset_ref` (S5a, ruling FL23) for such an addendum; the column `asset_id` cannot be corrected. Without more, asset-keyed reads (packet, board, valid-through, cover finder) would still use the wrong vehicle. Design below adds a small effective-vehicle read helper; this is a consequence of FL23, not a change to it.
- F4-FLT-58 lists the roadside disposition and out-of-service order as regulated: both fit as pack record types with `signature_level` and a closing locked status.

## Design

- Layouts (data): every Fleet regulated layout sets `lock_on_signing: true`, closing statuses (`statuses[].closing`), `regulated: true`, and a layout field `vehicle` of kind `asset_ref`, filled from the column at create. Structural test over the Fleet pack file names any regulated layout missing these.
- Effective vehicle helper (additive, one function): `PackRecordVehicle.EffectiveAssetId(record, addenda)` returns the target of the latest `field_change` addendum on `vehicle` (that the user could see), else the column `asset_id`. Fleet reads that group by vehicle (board dataset FL22, vehicle packet, valid-through derivation, DVIR hold check) use it. The original row and the addendum both stay; the packet shows the original and the correction with date and reason. The corrected-to vehicle must exist, be in the same organization and be visible to the corrector (404 otherwise).
- Addendum rule for Fleet: reason 3 to 1000 characters (existing); the corrector needs `pack_records.sign` at the site of both the old and the new vehicle (a correction that moves a record between sites needs both). A DVIR or certification addendum never removes a defect row or an outcome: only `field_change` to layout fields not marked `immutable` (new layout flag, data, additive) and notes.
- Endpoints (reused): `POST /pack-records/{id}/addenda` (permission as built: `pack_records.edit` plus signing meaning per layout); refusals `409 record_locked`, `409 record_sealed_regulated`. No new routes.
- Audit: `records.packaddendum.added` and the existing refusal rows, same transaction; payload carries old and new value, reason, user, source. Retention: addenda follow the parent record's retention (existing). RS: signatures, audit, retention (addendum cannot shorten retention; unchanged).
- Tests are the main work: verify the whole chain on each Fleet type, including the wrong-vehicle case.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the original and the correction must both show, with who and why; a fix that makes the first version vanish is what an auditor distrusts.
- Terrence Boudreaux [SME]: wrong-truck reports happen at shift change; the correction must move the report to the right truck's file without touching the original.

## Acceptance

### FLT-58-AC1: wrong-vehicle report fixed by addendum (source acceptance)
- **Given** DVIR "DVIR-2027-03-02-T14" signed 2027-03-02 18:12 America/Chicago against vehicle "TRK-14" (locked), the correct vehicle is "TRK-41"
- **When** a user with `pack_records.sign` at both sites adds a `field_change` addendum on layout field `vehicle` (new value TRK-41) with reason "Driver scanned the next bay's code" on 2027-03-03
- **Then** the original record and `asset_id` (TRK-14) are unchanged, the addendum row shows old TRK-14, new TRK-41, reason, user and time, the TRK-41 vehicle packet and board lists the report, and the TRK-14 packet shows it as "corrected to TRK-41 on 2027-03-03"

### FLT-58-AC2: edit after signing refused, no reopen (negative)
- **Given** the same locked DVIR and a certification "CERT-0042" that is signed and closed
- **When** a user edits a defect description with `PUT /pack-records/{id}`, edits the vehicle field directly, and tries to reopen the closed certification
- **Then** the first two answer `409 record_locked` with the message "This record is signed and locked. Add an addendum with a reason instead of editing it.", the third answers `409 record_sealed_regulated`, nothing changed, and each refusal is audited

### FLT-58-AC3: addendum with a short reason or a non-layout field refused (negative)
- **Given** the locked DVIR
- **When** a user adds an addendum with reason "ok" (2 characters), and another naming field code `asset_id`
- **Then** the first is refused naming the reason length (3 to 1000), the second is refused with "is not a field of this record type", and no addendum row is created

### FLT-58-AC4: cannot erase a defect or outcome by addendum
- **Given** the locked DVIR with defect row 1 "Left brake chamber leaking" and certification outcome `repaired`
- **When** an addendum tries to set the defect row to empty and another sets the outcome to `repair_unnecessary`
- **Then** both are refused because the fields are immutable by layout; a `note` addendum "Defect text corrected: right brake chamber" is accepted and shown next to the original

### FLT-58-AC5: isolation with negative control
- **Given** Alpha's DVIR on TRK-14 and Bravo's vehicle "TRK-41" (same code in another organization), and an Alpha user at the TRK-14 site only
- **When** an Alpha user names Bravo's vehicle id as the corrected vehicle, and the out-of-site Alpha user posts the addendum
- **Then** the first answers `404` as an unknown vehicle, the second answers `404` as an unknown record, and neither writes a row; NC1 (Alpha user with both sites corrects to Alpha TRK-41, 200) and NC2 (the Bravo user cannot read the addendum)

### FLT-58-AC6: audit in the same transaction
- **Given** the successful correction of AC1
- **When** it is saved
- **Then** one `records.packaddendum.added` row (record id, field `vehicle`, old, new, reason, user, source `ui`) is committed in the same transaction as the addendum; an import or API-key source attempting it is refused with `regulated_action_person_only`

### FLT-58-AC7: two addenda at once (concurrency)
- **Given** two users submit a `vehicle` correction for the same record at the same moment with the same `X-Client-Operation-Id` from one device, and a different one from a second user
- **When** both are processed
- **Then** the repeated operation id returns the first result without a second row; the second user's different correction is stored as a later addendum, the effective vehicle is the later one, and both remain visible

## Deferred

None. The `immutable` layout flag and the effective-vehicle helper are built in this round (R5 follows R4): this round also switches the R4 vehicle packet, board and valid-through reads, and the R2 hold check, from the column `asset_id` to the helper, with a test per read.
