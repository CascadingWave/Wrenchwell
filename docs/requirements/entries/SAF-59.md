---
id: SAF-59
title: "Overhead crane inspection tiers and certification"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-59 (Must, Pack-1); CORE PMS-23, WOM-48, AST hierarchy DC1, PEN-42, PEN-28"
tag: PARTIAL
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S5", "Run 12 Addendum S1", "Run 12 Addendum S23", "Run 12 Addendum S27", "PEN-42", "PEN-28", "DC1"]
owner-overlap: "SAF-60 (idle and standby), SAF-61 (deficiencies), SAF-58, SAF-68 (retention, R6), PEN-13 pack records, PEN-42 valid-through"
screens: []
components: []
---

# SAF-59 - Overhead crane inspection tiers and certification

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-59 | **Overhead crane inspection tiers and certification.** A crane asset class gets: an **initial inspection** record before first use of a new or altered crane; a **frequent** tier (daily to monthly; items per the source list); and a **periodic** tier (1 to 12-month intervals, set per crane by the licensee, per source 1910.179(j)(1)(ii)). **Hooks and hoist chains** are tracked as components of the crane with their own identifier (serial or other identifier); each gets a daily visual check and a **monthly inspection with a certification record**: date, signature of the person who inspected, and the item's identifier. The certification is a regulated record (addenda only). Extension point: PMS-23, WOM-48, AST hierarchy (DC1). | Must (Pack-1) | REG [V] 1910.179(j)(1)(i), (j)(1)(ii), (j)(2)(i) to (iv), (j)(3)(i) to (x) | Item lists belong to the licensee's safety person |

## Grounding

Tag: PARTIAL (G4). REUSE: asset hierarchy (hook and chain as child assets with tag and serial), the two inspection tiers, certificate fields, sealed regulated inspection, certification record, derived valid-through. NET-NEW: initial inspection event, certified-by-signature link, identifier-required refusal, the tier labels.

Evidence:
- Hierarchy: `app.asset.parent_asset_id`, `serial_number` (`M008_AssetCore.generated.sql:107,110`), `ix_asset_parent` `:455`, closure trigger `M008.controls.sql:55`.
- Tiers: PM kinds `inspection_preuse` and `inspection_periodic` (`M047_PmCore.sql:86`, PMS-23).
- Periodic record: `InspectionInstance` with inspector, contractor, certificate, finding level; seal by a different person with `scheduling.approve` (`InspectionService.cs:374-398`), frozen after seal, addenda only.
- Valid-through: `ValidityDeriver` (`ValidityDeriver.cs:87`), `app.derived_validity` (M100), PEN-42.
- Certification of an asset: `app.certification.subject_type = 'asset'` (`M095:296`).
- No event for a new or altered crane: `PmR4Contracts.cs:95-110` has 7 codes, none for asset created or altered.

SAF findings (G4): F1 the inspection seal is a second-person seal, not a `record_signature`; a Part 11 level signature exists only on pack records and certifications. F2 the identifier-required refusal does not exist: asset tag is always present, `serial_number` is optional (`M008:110`). F3 "(j)(1)(i) initial inspection" needs an event.

## Design

Pack data (S1, structure only, no item text beyond starter skeletons marked "starter, review by your safety person"): asset classes `overhead_crane`, `crane_hook`, `crane_chain`; checklist templates carrying a new additive column `checklist_template.inspection_tier` (`initial`, `frequent`, `periodic`, nullable; new migration, number assigned at build); PM definitions on the class (daily pre-use visual check for crane, hook and chain; frequent tier; periodic tier with interval 1 to 12 months chosen per crane by the licensee; hook and chain monthly with `certificate_required`); the pack record type `crane_component_certification`.

Initial inspection: event allow-list gains `asset_created` and `asset_altered` (one dictionary line each, shared by the PEN07 structural test). `asset_altered` is entered by a person through the asset event route (audit `assets.asset.altered_recorded`), never inferred. A non-regulated event PM `ww_safety.crane_initial` creates one initial-tier inspection due that day for the crane. The asset page shows "Initial inspection pending" until a sealed passed initial inspection exists. The product records and reminds; it does not block use of the crane other than through the return-to-service gate (SAF-60) when the crane is idle or out of service.

Hook and chain certification: pack record type `crane_component_certification` (regulated, closing status `certified`, locked on signing per S5f, addenda only afterwards; fields: item_identifier text required at certify, inspected_on date, result choice, linked component asset via `pack_record_link`, inspector via signature). Signature meaning "inspected", level from PEN-14 (Part 11 default for the type unless the licensee sets simple). The item identifier defaults from the component's `serial_number`; required-at-certify (S5e) refuses a blank identifier with the empty field named. The monthly PM cycle for the component opens a draft record; certifying is a person-only signature (S27).

Endpoints reused: `POST /pack-records`, `PATCH`, `POST /pack-records/{id}/sign` (area `pack_records`, verbs create, edit, sign), inspection routes (existing), `GET /assets/{id}` (assets.view). Audit: `records.packrecord.created`, `records.packsignature.signed`, `records.signature.refused`, `records.packrecord.closed`, `records.packaddendum.added` (existing), plus new `assets.asset.altered_recorded`. Retention record type: `crane_component_certification` registered with the loader; default keep, source "none stated" (S23), shorter setting needs `retention.acknowledge_floor`. Screens: none new.

RS: signatures, retention, audit, roles.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a certificate with no item identifier is useless in an audit; refuse at sign, name the empty field.
- Anil Raman [SME]: a hook that gets swapped between cranes must carry its own identifier and history; the parent link is not the identity.

## Acceptance

### SAF-59-AC1: monthly hook certification, signed and locked
- **Given** crane CR-07 at Plant 1 (America/Chicago) with hook component HK-07-A (serial H-883412), inspector Joseph Thibodeaux holding `pack_records.sign`
- **When** on 2027-03-31 Joseph completes the monthly checklist, opens the certification record, sees item identifier H-883412 prefilled, and signs with meaning "inspected"
- **Then** the record is `certified`, `inspected_on` is 2027-03-31, one `record_signature` exists with a 32-byte hash, the record is locked (a field edit is 409 `record_sealed`), and a later correction is only an addendum with a reason

### SAF-59-AC2: identifier required (negative)
- **Given** chain CH-07-B with no serial number and an empty `item_identifier`
- **When** Joseph tries to sign the certification
- **Then** it is refused 422 `required_field_missing` naming "Item identifier", no signature row exists, and entering "CH-07-B tag 41" lets the signature proceed

### SAF-59-AC3: initial inspection on a new or altered crane
- **Given** a new crane CR-09 added on 2027-04-12, and later a person records `asset_altered` on 2027-09-02
- **When** the PM engine runs
- **Then** one initial-tier inspection due 2027-04-12 and one due 2027-09-02 exist, the asset page shows "Initial inspection pending" until each is sealed, and `assets.asset.altered_recorded` is written for the second

### SAF-59-AC4: tenant isolation with negative control
- **Given** CR-07 of organization Alpha, a Bravo user, and an Alpha user whose sites exclude Plant 1
- **When** each opens the certification record and tries to create one for HK-07-A
- **Then** both get 404 with the same body as an unknown id and see no row; negative control NC1 is the Plant 1 inspector reading it (200), NC2 creating one (201)

### SAF-59-AC5: AI or rule cannot sign a certification (negative, S27)
- **Given** a rule set and an AI service account
- **When** each attempts to sign or create `crane_component_certification` records
- **Then** both are refused with a named reason and audited with `actor_kind`; no signature row exists (the table CHECK also refuses a non-human actor)

### SAF-59-AC6: audit in the same transaction, idempotent sign
- **Given** the signing request of AC1 with `X-Client-Operation-Id` 0192f0dd-5900-7000-8000-000000000001, and a case with a failing audit writer
- **When** sent twice, and once under the failing writer
- **Then** one signature and one `records.packsignature.signed` row exist for the pair; under the failing writer no signature row exists

## Deferred

Item lists belong to the licensee's safety person (source note); no item text ships beyond the starter skeleton. Practitioner review of the tier PM intervals is an owed human check (S30).

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Before first use of a new or altered crane the product records and reminds, it does not block (S38, D6). The certification is reached by the generic new page with ?assetId=; an entry from the hook's asset page needs class-to-record-type data (F816, Tier 2). The orchestrator closes after merge.
