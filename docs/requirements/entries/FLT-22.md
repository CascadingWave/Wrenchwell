---
id: FLT-22
title: "Retention defaults from the source, shipped as pack data with citations and a floor"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-22 (F4-C) and its table, FG2; grounding G3 (FLT-22)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL6", "Run 13 Addendum FL26", "Run 13 Addendum FL29", "Run 13 Addendum FL1", "PEN-15", "PEN-13", "D10a", "FLD5"]
owner-overlap: "PLT-37 (pack data), PLT-23 and WOM-49 (retention), PEN-15 (floor and acknowledgment), SAF-68 (holder verb), FLT-21 (core types), FLT-47 (qualification rows, R4), FLT-09 (unverified marker, R1)"
screens: ["Retention policies (existing admin screen: citation, floor and unverified marker columns)"]
components: []
---

# FLT-22 - Retention defaults from the source

## Requirement

**Retention defaults from the source.** The pack supplies these defaults as data (PLT-37), each with its citation. A shorter customer setting needs a recorded acknowledgment (**CORE GAP FG2**). User delete is blocked inside retention; legal hold overrides; default after expiry is keep (D10a). See the table below.

| Record | Default retention | Starts from | Source [V] |
|---|---|---|---|
| Driver vehicle inspection report, repair certification, driver review certification | 3 months | date the written report was prepared | 396.11(a)(4) |
| Periodic inspection report (original or copy) | 14 months | date of the inspection report | 396.21(b)(1) |
| Roadside inspection report copy | 12 months | date of the inspection | 396.9(d)(3)(ii) |
| Inspector qualification evidence (396.19) | while the person performs annual inspections, then 1 year | end of the inspector role | 396.19(b) |
| Brake inspector qualification evidence (396.25) | while employed in that capacity, then 1 year | end of the brake inspector role | 396.25(e) |
| Vehicle maintenance records | see FLT-21 | record date; disposal date | 396.3(c) |
| Intermodal equipment provider driver reports | 3 months | date the report is submitted | 396.11(b)(4), 396.12(d) |

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] as in the table; CORE WOM-49, PLT-23

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: manifest `record_types[].retention`, versioned upsert, the never-lower floor rule, the proposer acknowledgment (FG2 built). NET-NEW: field-date anchors, the `qualification.ended` anchor (R4), the holder rule beyond the Safety umbrella, the shipped Fleet table.

- Defaults as pack data: `record_types` items with `retention {period_value, period_unit, basis, citation, floor_value, floor_unit, anchor_kind, anchor_event, anchor_event_b, anchor_link_relation, effective_from}` (`Retention/PackContentHandlers.cs:54-90`); floor never lowered (`RetentionFloorRule.Check`, refusal `retention_floor_lowered`, `:61-66`); period below its own floor refused `retention_period_below_floor` (`:100-107`); Safety precedent `Packs.Content/safety/safety_equipment.pack.json:417-421,445-449`.
- Acknowledgment: `RetentionService.ProposeAsync` raises 422 `below_floor` unless `acknowledgment.reason` is 10 to 1000 characters (`RetentionService.cs:273-297`), table `rules.retention_acknowledgment` (`M090:32-60`), audit `records.retention.floor_acknowledged`, two-person approval `ApproveProposalAsync`.
- Anchors available are closed, created, signed (`RetentionAnchors.cs:32`); "date written report prepared", "date of the inspection report", "date of the inspection" are field dates and are not available. `qualification.ended` is registered but unavailable (`RetentionAnchors.cs:33`; refused 422 `anchor_source_unavailable` `RetentionService.cs:519`).
- Holder rule: `retention.acknowledge_floor` (`Access.Contracts/AccessContracts.cs:53,154,216`) applies only to the `safety` umbrella (`RetentionService.cs:353,424-432`, constant `SafetyUmbrella`).
- Pack file location and seed row: `Wrenchwell.Packs.Content/fleet/*.pack.json`; pack row `{ "code": "fleet" ... }` at `Data/Seed/system-seed.json:19`.

F4- findings:
- F4-FLT-22a: F4 cites "PLT-37" for pack-supplied defaults; the working path is `record_types.retention` (PEN-13 and the Run 12 loader), PLT-37 is the principle.
- F4-FLT-22b: F4 "default after expiry is keep (D10a)" holds as `purge: false` and `NeverEligible`; a purge policy can exist only for a type with `purge: true`, so none can be created for these types.
- F4-FLT-22c: F4 "3-month DVIR": no pack purge exists for pack record types by default (`purge: false` is the Run 9 default); expiry makes a record eligible for review, never deleted.

## Design

- Pack data (the Fleet manifest, `record_types[].retention`, versioned, each with `citation`, `floor` equal to the period, `purge: false`, content version stamped and the FLT-09 `unverified` marker until the release gates close, Addendum FL26):

| Record type code | Period | Floor | Anchor | Citation |
|---|---|---|---|---|
| `dvir` (with `dvir_certification` and the driver-review certification following it) | 3 months | 3 months | field date `pack_record.field:occurred_at` | 396.11(a)(4) |
| `periodic_inspection_report` | 14 months | 14 months | field date `pack_record.field:inspection_date` | 396.21(b)(1) |
| `roadside_inspection` | 12 months | 12 months | field date `pack_record.field:inspection_date` | 396.9(d)(3)(ii) |
| work orders, inspection records, `bus_exit_test` | two slots | see FLT-21 | see FLT-21 | 396.3(c) |

- Table rows 4 and 5 (inspector and brake inspector evidence, anchor `qualification.ended`, 1 year) are authored in the R4 manifest slice (FLT-47), because the anchor becomes Available there; until then the loader refuses them with the existing 422 `anchor_source_unavailable`. Row 7 (intermodal provider reports) is not shipped (FLT-11 is deferred by Addendum FL29).
- Additive core: (1) field-date anchor `pack_record.field:<code>` in `RetentionAnchors` (the manifest validator requires the named layout field to exist, be a date or datetime and be required; the date is site-local; an empty or later-addended field waits unstamped); (2) the DVIR child certifications follow the `dvir` type through the existing `follows` column (the Developer verifies the PEN-28 certification table is registered so; if not, the two rows get their own record type with the same period); (3) holder rule: `HolderRuleAppliesAsync` reads the pack's `umbrella_code` from pack data instead of the `SafetyUmbrella` constant (the Fleet pack row ships `umbrella_code = fleet`), so `retention.acknowledge_floor` also governs Fleet floors (working default, conservative, reversible; recorded for Owner in the rulings register as RS retention).
- Endpoints (existing): `GET /retention/policies` and `POST /retention/policies` (`retention.view`, `retention.edit`), approval `POST /retention/policies/{id}/approve`, acknowledgment as built; no new route. Screen: the existing retention policy screen gains citation, floor and unverified columns (no new screen).
- Audit (same transaction): new `records.retention.default_loaded` (record type, version, period, floor, citation, unverified flag; written by the loader; if an equivalent event exists on main, reuse it), reused `records.retention.floor_acknowledged`, `records.retention.anchor_stamped` (FLT-21). Retention: the defaults are data; no new record type from this entry. RS (retention): floors can only be lowered with the acknowledgment; every period is a source reading marked unverified until the gates close.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: retention that is the same for every record type is the failure; 3 months for the driver report, 14 months for the inspection report, and the vehicle-file clock are three different clocks.
- Walter Fontaine [SME]: a default shown with its citation and "unverified" is honest; a shorter setting must leave a recorded reason, and nobody should be able to delete inside the period.

## Acceptance

### FLT-22-AC1: defaults load as data with citation and marker (source acceptance)
- **Given** organization Alpha switches the Fleet pack on at Depot North
- **When** the loader applies the manifest
- **Then** the policy list shows `dvir` 3 months (396.11(a)(4)), `periodic_inspection_report` 14 months (396.21(b)(1)) and `roadside_inspection` 12 months (396.9(d)(3)(ii)), each with floor equal to the period, `purge` false, the pack content version, the `unverified` marker, and one `records.retention.default_loaded` row per type

### FLT-22-AC2: a shorter customer setting needs a recorded acknowledgment (negative, then success)
- **Given** an administrator proposes 10 months for `periodic_inspection_report` on 2027-02-01
- **When** the proposal has no acknowledgment, then carries reason "Customer keeps scans in a separate archive" (a 10 to 1000 character reason) and a second administrator approves
- **Then** the first is refused 422 `below_floor`; the second is accepted after approval, `records.retention.floor_acknowledged` is written with both users, and a holder without `retention.acknowledge_floor` is refused (Fleet now follows the holder rule)

### FLT-22-AC3: end dates start from the field date, site-local
- **Given** DVIR with `occurred_at` 2027-03-02 22:30 America/Chicago (stored 2027-03-03 04:30 UTC), a DVIR dated 2027-11-30, a periodic report with `inspection_date` 2027-03-02, a roadside report dated 2027-01-31
- **When** the pass stamps them
- **Then** the end dates are 2027-06-02, 2028-02-29 (2027-11-30 plus 3 months, clamped in the leap year), 2028-05-02 and 2028-01-31; a record whose anchor field is empty shows "no end date" and is not eligible

### FLT-22-AC4: delete blocked, hold overrides, nothing expires into deletion
- **Given** the DVIR above after 2027-06-02 and an administrator who attempts a purge policy for `dvir`
- **When** a user tries to delete the row and the policy is created
- **Then** the delete is refused (WW002), the purge policy is refused because the type cannot be purged, the record is "eligible for review" only, and a legal hold keeps it after the date

### FLT-22-AC5: sequencing and scope are enforced by the loader
- **Given** a manifest item that names anchor `qualification.ended` before FLT-47 makes it Available, and an item for `intermodal_driver_report`
- **When** the loader validates
- **Then** the first is refused 422 `anchor_source_unavailable`; the second type is not in the shipped manifest (FLT-11 deferred)

### FLT-22-AC6: isolation with negative control
- **Given** Alpha's org override policies and an administrator of organization Bravo
- **When** Bravo lists policies and posts a proposal against Alpha's policy id
- **Then** Bravo sees only its own rows and the post answers 404 with the unknown-id body; negative control NC1 (Alpha lists, sees own override) and NC2 (Alpha proposes within floor, 200)

## Deferred

Intermodal equipment provider driver reports (table row 7): FLT-11 is a Could (Later) row deferred by Addendum FL29; no record type or default is shipped. Rows 4 and 5 data are built by R4 under FLT-47 when the anchor becomes available.
