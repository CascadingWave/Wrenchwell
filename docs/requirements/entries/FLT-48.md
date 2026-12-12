---
id: FLT-48
title: "Official out-of-service order"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-48 (F4-G); grounding G4 (FLT-48)"
tag: PARTIAL
decisions: ["FL1", "FL21", "FL23", "FL26", "FL19"]
owner-overlap: "WOM-47 (out of service), WOM-28 (return to service sign-off), D4a (no override), SAF-58 (OOS by check), PEN-52 (switch-off block), FLT-28/30 (hold is separate), FLT-42 (return screen), FLT-49 (roadside report), FLT-58"
screens: ["Pack records (existing generic list and detail; entries section)", "Asset detail (existing; return to service dialog)"]
components: []
---

# FLT-48 - Official out-of-service order

## Requirement

**Official out-of-service order.** A record for an order by authorized personnel that a vehicle is out of service: date and time, issuing agency or person, inspection report reference, the repairs the order requires (each becomes a work order task), and a tick "out-of-service sticker applied". The vehicle is set out of service (WOM-47) with reason "official order". **It cannot return to service until each required repair has a recorded completion and a return-to-service sign-off, with no override** (D4a). The product shows an informational note: "operate" includes towing, except by crane or hoist; and the sticker must not be removed before repairs are complete. A "sticker removed" tick is recorded with who and when. Extension point: WOM-47, WOM-28, D4a.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.9(c)(1) to (3); CORE WOM-47, WOM-28, D4a; SME:TB

Open question (F4 file): 396.9 was amended 2026-06-22 [U]; confirm at the release gate

## Grounding

Tag: PARTIAL. REUSE: pack record with entries, corrective work order endpoint, close requirements by data, the OOS service and its sign-off refusal. NET-NEW (additive): the source `official_order`, one return-gate data hook, and entry completion rules.

- Entries: `pack_record_entry` (M113, repeating rows with own actor and time and a status); link kinds include work_order, asset, pack_record (M113_PackRecordLinksEntries.sql:29). Corrective work order per record: `POST /pack-records/{id}/corrective-work-orders` (Retention/PackRecordService.cs:294-340, person-only, creates via `ICorrectiveWorkOrders` and links).
- Close gate by data: `PackCloseRequirements` kinds `all_in_status`, `latest_in_status`, `codes_present`, `slots_signed` (Retention.Contracts/LockoutR12Rules.cs:342-364).
- Set out of service: `IOutOfServiceService.SetByCheckAsync` (Assets/EquipmentR12.cs:112, person-only :116); sources whitelisted `[preuse, inspection, step_limit]` (:110, Data/OutOfServiceEpisodes.cs:18), DB CHECK widened in M125 to the same three; the manual path needs a reason from the values list "out-of-service reason" (AssetService.Status.cs:19, :97-98).
- Return without override (D4a): `AssetService.WorkOrderDowntime.cs:68 EnsureNoOpenEpisodeAsync` throws 409 `signoff_required`; the status path calls it at AssetService.Status.cs:133; `IReturnToServiceGate` adds confirmation items (EquipmentR12.cs:339) and block qualifications (:356). No gate item ties the return to the order record's repairs.
- Hold is separate: PEN-37 (Assets/Holds.cs:168), not the OOS path; the official order is a real downtime episode.

Findings:
- F4-FLT-48a: "sets the vehicle out of service with reason official order": the entry point exists with a three-value source whitelist; a fourth source needs a code constant and an M125-style CHECK widening (small, additive).
- F4-FLT-48b: the sign-off half of "no return until" is built (`signoff_required`); "each repair complete" is not tied to the order record.
- F4-FLT-48c: "sticker removed tick with who and when" fits an entry (actor and time are stamped); core has no sticker concept.
- F4-FLT-48d: the informational note is content, not code. Because it paraphrases the regulation, it ships as pack data with the `unverified` marker and a citation field until the 396.9 release gate closes (FL26, owed human check), not as hard-coded UI text.

## Design

- Record type `out_of_service_order` (FL1; G4 called it `official_oos_order`): regulated, layout, lock on signing, addenda only. Layout fields: `ordered_at` (datetime, site-local, required; becomes occurred_at), `issuing_agency` (text), `issuing_person` (text; one of the two required), `inspection_report_ref` (text, or a `pack_record_link` of kind `pack_record` to a `roadside_inspection`), `vehicle` (`asset_ref`, correctable by addendum, FL23), `sticker_applied` (bool). Statuses: `ordered` (open), `closed` (closing). Entries: `required_repair` (description, status `open` or `completed`, completion date, linked work order) and `sticker_event` (kind `applied` or `removed`, own actor and time). Info note text: layout key `info_note` (pack data, `unverified`, citation in the `citation` field).
- Create: `POST /pack-records` (`pack_records.create`, operation id) in one transaction also sets the vehicle out of service through `IOutOfServiceService` with new source `official_order` and reason "official order" (config list `out-of-service reason`, value shipped by the pack). The caller needs the permission the manual out-of-service change needs at the vehicle's site; without it the whole create is refused 403 and no record exists. A vehicle already out of service (open episode) reuses that episode (no second episode); the payload records `episode_reused`.
- Each `required_repair` becomes a work order through the existing corrective endpoint (`POST /pack-records/{id}/corrective-work-orders`), one per entry; the work order type defaults from the pack list.
- Completing a repair entry (`PATCH /pack-records/{id}/entries/{entryId}/status`, `pack_records.edit`): refused 409 `repair_work_order_not_completed` while the linked work order is not Completed; a repair done outside needs a completion note (3 to 1000 characters) and no work order. Completion stamps date, actor and time; event `records.oosorder.repair_completed`.
- Close: `close_requires all_in_status` over `required_repair` = `completed`; signing slot 1 (meaning "order cleared", role Supervisor or Approver) closes the record. While any repair is open the close answers 409 `status_clearance_required` listing the open repairs.
- Return gate hook (additive, Assets, data driven): vehicle class data key `return_blocking_record_types` (value `["out_of_service_order"]`); `IReturnToServiceGate` and the status path refuse 409 `official_order_open` (no override, no reason field accepted) while a non-closed record of a listed type exists for the asset, naming each open repair; after the record is closed the existing return-to-service sign-off (WOM-28) still must be recorded (`signoff_required`, built). Refusal audited as `assets.outofservice.return_refused_order`.
- Sticker: `sticker_event` entries record applied and removed with actor and time (`records.oosorder.sticker_recorded`); a removal recorded while a repair is still open is stamped `before_repairs_complete: true` in the entry and the audit payload and shown in the vehicle file; the product does not forbid the tick (the source states a note, not a block).
- Retention: the source gives no period for the order; keep by default; the FLT-22 table (R3) may add a policy row; the record is in the vehicle file (FLT-50). RS (signatures): signed by a person; AI, rule, import and sync actors refused `regulated_action_person_only`.
- Audit: existing `records.packrecord.created`, `records.packsignature.signed`, `records.packrecord.closed`, `records.packaddendum.added`, `assets.outofservice.set_by_check` family; new `assets.outofservice.set_by_order`, `assets.outofservice.return_refused_order`, `records.oosorder.repair_completed`, `records.oosorder.sticker_recorded`. Migration: widen `asset_status_event_source_check` and the `OutOfServiceSources` constant by `official_order` (new migration, number assigned at build).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a truck with an agency's sticker on it is not the same as a truck waiting for a part; no override, and the shop should see every repair on one list.
- Walter Fontaine [SME]: the order, its repairs and the person who cleared it are one signed record; an edit after signing is an addendum.

## Acceptance

### FLT-48-AC1: the order sets the vehicle out of service and creates repair work orders (source acceptance)
- **Given** vehicle 114 in service at Depot North and supervisor Gina Broussard with the OOS permission and `pack_records.create`
- **When** on 2027-03-10 at 08:15 (America/Chicago) Gina records an order from agency "State Highway Patrol", report ref RI-2027-0310, sticker applied, with repairs "Replace left front brake chamber" and "Repair air line leak at gladhand"
- **Then** the vehicle shows out of service with reason "official order" (source `official_order`, `assets.outofservice.set_by_order`), two work orders are created and linked, the info note is shown (marked unverified), and one `records.packrecord.created` row is written in the same transaction

### FLT-48-AC2: return is refused while a repair is open, with no override (negative)
- **Given** the order of FLT-48-AC1 with the brake chamber repair completed and the air line repair open
- **When** on 2027-03-11 a planner with every status permission tries to return vehicle 114 to service, with a reason "Shop lead approves"
- **Then** the call answers 409 `official_order_open` listing "Repair air line leak at gladhand", the reason is ignored (no override path exists), `assets.outofservice.return_refused_order` is audited, and the vehicle stays out of service

### FLT-48-AC3: return needs both the closed order and the sign-off
- **Given** both repairs completed on 2027-03-12 (work orders Completed) and the order closed by Gina's signature
- **When** the planner returns the vehicle without a return-to-service sign-off, then with the sign-off signed by a permitted person
- **Then** the first call answers 409 `signoff_required` (as built); the second succeeds and the episode closes; a close attempted earlier with one repair open answered 409 `status_clearance_required`

### FLT-48-AC4: a repair cannot be marked complete while its work order is open
- **Given** repair entry "Replace left front brake chamber" linked to work order WO-2027-0431 in progress
- **When** a user marks the entry completed on 2027-03-10
- **Then** the call answers 409 `repair_work_order_not_completed` and the entry stays open; for a repair done elsewhere, a completion note "Done at Gulf Coast Truck Repair, invoice 8841" is accepted with no work order

### FLT-48-AC5: sticker ticks carry who and when
- **Given** the order with a sticker applied tick by Gina on 2027-03-10 08:20
- **When** a user records "sticker removed" on 2027-03-11 while one repair is still open
- **Then** the entry stores the user and the instant, carries `before_repairs_complete: true`, `records.oosorder.sticker_recorded` is written, and the vehicle file shows the flag

### FLT-48-AC6: an existing episode is reused (idempotency and concurrency)
- **Given** vehicle 114 already out of service on 2027-03-10 for a transmission repair, and the order create sent with client operation id c3d1-40
- **When** Gina creates the order and the request is retried with the same operation id
- **Then** no second episode is opened (`episode_reused: true`), the retry replays the first answer and writes no second record or audit row

### FLT-48-AC7: isolation and person-only with negative controls
- **Given** Alpha's order, an administrator of Bravo, an Alpha user at Depot South only, and an AI actor
- **When** Bravo and the Depot South user call `GET /pack-records/{id}`, and the AI actor calls create with a vehicle id
- **Then** the first two get 404 with the unknown-record body, the AI call is refused 403 `regulated_action_person_only` with one `records.regulatedaction.refused` row and no episode; negative control NC1 (Gina reads, 200) and NC2 (Gina adds an addendum, 200)

## Deferred

None. The note text and the sticker wording stay `unverified` until the 396.9 release gate (amended 2026-06-22) is read by a person (FL26, owed human check).
