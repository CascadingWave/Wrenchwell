---
id: SAF-68
title: "Retention defaults for pack record types"
module: "Pack A Safety (SAF, Module F1)"
priority: "Must (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-68; core WOM-49, PLT-23; core gap G2; decision D10a, SFD6"
tag: REUSE
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S23", "Run 12 Addendum S30", "F1 SFD6"]
owner-overlap: "PEN-15 retention floor, PEN-16 anchors, SAF-14 versioned pack data, SAF-47 and SAF-50 permit types, every pack record type of rounds R1 to R6, SAF-69 packet, SAF-71"
screens: []
components: []
---

# SAF-68 - Retention defaults for pack record types

## Requirement

Full source row text (verbatim):

| SAF-68 | **Retention defaults for pack record types.** The pack data (SAF-14) lists a default per record type with its source or "none stated". Canceled confined-space permit: **minimum 1 year** (per source 1910.146(e)(6)). Hot work permit under a covered process: **kept on file until the hot work is complete** (per source 1910.119(k)(2)); after that the licensee setting applies. Lockout inspection certification, training certification, crane hook and chain certification, PPE hazard-assessment certification, truck operator certification: **no retention period stated in the sections read**; default is keep (D10a) until the licensee sets one. The pack defines these as "minimum from source" values; an administrator cannot set a retention shorter than a "minimum from source" value without a recorded reason and counsel acknowledgment. Legal hold overrides all. Extension point: PLT-23, WOM-49. **CORE GAP G2.** | Must (Pack-1) | REG [V] 1910.146(e)(6), 1910.119(k)(2); analysis section 4; CORE WOM-49, PLT-23, D10a | Retention periods for certifications are for counsel; check full text and OSHA guidance |

## Grounding

Tag: REUSE (G1). The floor, the acknowledgment, the report, the anchors and keep-by-default exist (PEN-15, PEN-16); the pack supplies data. The build pieces that this row needs are pack-wide and land in R1 (Addendum section 4: manifest loader and versioned upsert S1, floors and the verb S23); R6 owns the end-to-end VERIFICATION across every record type of the pack (this entry's remaining work is the data check and the tests below, and a defect report if an R1 piece is missing).

Evidence (G1; paths relative to C:\REPOS\Wrenchwell_run12):
- Floor columns `rules.retention_policy.source_floor_value/unit` (pack_default scope only) and `rules.retention_acknowledgment` (`backend/src/Wrenchwell.Data/Migrations/Sql/M090_RetentionFloorAnchors.sql:16-80`); event `records.retentionfloor.acknowledged` (`PackRecordContracts.cs:26`).
- Save-time enforcement: shorter than the floor without acknowledgment is 422 `retention_below_floor`; reason 10 to 1000 characters; applies to stamps from the approval date only; a stamp is never lowered (`RetentionService.cs:266-310,375-382`, trigger `rules.tg_retention_stamp_monotonic`).
- Pack default policy from the manifest: `RegisterPackDefaultPolicyAsync` (`SystemSeeder.Packs.cs:103-119`; `period_value >= 1`, units day, month, year; bases regulation, contract, company_policy).
- Anchors: `pack_record.closed`, `pack_record.signed`, `asset.retired`, `asset.disposed` evaluate; `qualification.ended`, `asset.use_discontinued` are registered but unavailable (`RetentionAnchors.cs:24-33`).
- Insert-once: registration is `ON CONFLICT (code) DO NOTHING` (`SystemSeeder.RecordTypes.cs:98`) and the pack default policy writes only version 1 (`SystemSeeder.Packs.cs:114-115`), so a v2 floor cannot land today (S1 fixes it).
- Tests exist for the floor: `backend/tests/Wrenchwell.Tests.Integration/Run9/R2RetentionFloorTests.cs:73-223` (PEN15_AC1 to AC7).

SAF findings (G1 SAF-68 section 4, plus this writer):
- SAF-68a: F1 says "counsel acknowledgment"; the code records who and why. Resolved by S23: a person holding the new verb `retention.acknowledge_floor` (not a counsel role) acknowledges.
- SAF-68b: "until the hot work is complete" cannot be a number of years; `period_value` must be at least 1. Resolved by S23: a 1-day period anchored at `pack_record.closed`; an in-progress record is unstamped (keep).
- SAF-68c: "canceled confined-space permit: minimum 1 year" needs a trigger event `cancelled` (exists in the allowed list) and a pack permit type; S23 fixes 12 months anchored at `permit.closed`.
- SAF-68d: "none stated" has no stored field; resolved as a manifest value (source text "none stated in the sections read") with no policy row, hence keep.
- SAF-68e (writer): S23 anchors the hot work floor at `pack_record.closed`, while the hot work permit is a permit (S17). The anchor source `permit.closed` must exist for the permit type or the permit must be paired with a pack record; the Developer confirms with the SAF-50 entry and reports a conflict if neither holds (spec section 10).

## Design

Remaining work in R6 (data and tests; no new tables):

1. The data check: every record type registered by the Safety manifest has a `retention` block in the manifest with a source citation or the text "none stated in the sections read". A structural test reads the manifest and the registered catalog (`rules.record_type` where `pack_code` starts with `safety`) and fails when a type has neither.
2. The values (Addendum S23): canceled confined-space permit floor 12 months, anchor `permit.closed`, basis regulation, citation "1910.146(e)(6)"; hot work under a covered process period 1 day, anchor `pack_record.closed`, floor 1 day, citation "1910.119(k)(2)"; certifications (lockout inspection, training, crane hook and chain, PPE hazard assessment, truck operator): source "none stated", no policy row, keep by default; legal hold overrides purge for all.
3. The administrator path: a shorter setting requires a reason (10 to 1000 characters) and an acknowledgment by a person holding `retention.acknowledge_floor` (new verb word, built in R1, with its `permission_action_check` widening); the acknowledgment applies from its approval date only and the report `GET /records/retention/acknowledgments` (`records.view`) lists it.
4. Versioned upsert (S1): a pack content version 2 may raise a floor or change a period for new records; existing stamps stay (monotonic); v2 lowering a floor on a type that already has stamped records is refused by the loader with 422 `pack_floor_lowered` naming the type.
5. Cross-pack matrix tests M1 to M5 (below) run over the registered catalog so a type added in any round is covered without editing the test.

Record types of the pack and the retention expectation the matrix verifies (codes as fixed in the owning entry; "none stated" means no policy row, keep, legal hold overrides):

| Record type (owning row, round) | Retention expectation | Locked or regulated expectation |
|---|---|---|
| Procedure document revision (SAF-16 to 22, R1) | manifest source line present; floor on the revision record (S6) | frozen at approval, person-only |
| Procedure header pack record (SAF-16, R1) | manifest source line present | regulated, addenda only |
| Exception claim (SAF-18, R1) | none stated | regulated, addenda only |
| Authorized, affected, other training (SAF-34, R1; qualification with scope) | none stated | person-only |
| Truck operator evaluation (SAF-36, R4; qualification) | none stated | person-only |
| Confined-space permit (SAF-47, 51, R2; `work_order_permit` with pack template) | cancelled: floor 12 months, anchor `permit.closed`, citation 1910.146(e)(6) | fields locked after first slot signature except post-sign entries |
| Hot work permit (SAF-50, R2) | covered process: 1 day anchored at closed, citation 1910.119(k)(2) | as above |
| Permit program review (SAF-49, R2) | none stated | regulated, addenda only |
| Lockout inspection certification (SAF-28, 32, R3) | none stated | regulated, locked on signing |
| Crane hook and chain monthly certification (SAF-59, R4) | none stated | regulated, locked on signing |
| Lockout record and its entries (SAF-37 to 44, R5) | none stated | regulated, entries append-only |
| Procedure exchange record (SAF-43, R5) | none stated | regulated |
| PPE hazard-assessment certification (SAF-07, R6) | none stated | regulated, locked on signing |
| PPE training (SAF-62, R6) | none stated | regulated, locked on signing |
| Safety incident (SAF-11, R6) | none stated | regulated, addenda after close, audit_reads true |
| Retention acknowledgment (core, M090) | follows the type | append-only |

Audit events (existing): `records.retentionfloor.acknowledged`, `records.recordtype.registered` (platform job record), `records.packrecord.closed` (anchor). Event for a refused v2 load: none; the load fails and writes nothing.

RS: retention, audit, export (hold and export follow the type), roles (the new verb).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: "none stated" is shown as "none stated", never as zero; keep is the default and a shorter setting needs a named person and a reason.
- Priya Nair [SME]: a floor that cannot be lowered by a pack update protects records already stamped; the loader refusal must name the type.

## Acceptance

### SAF-68-AC1: Every registered Safety record type has a retention line (matrix M1)

- **Given** the Safety manifest at content version 1 and the catalog after switch-on in Alpha
- **When** the structural test lists registered types with `pack_code` starting `safety` and the manifest retention blocks
- **Then** every type has either a citation and period or the text "none stated in the sections read", the counts of types and blocks are equal, and the test fails naming any type without one

### SAF-68-AC2: Canceled confined-space permit floor of 12 months

- **Given** confined-space permit CS-0031 at Plant 1 (America/Chicago) cancelled on 2027-03-10 and Administrator Alex Chen
- **When** the stamp is read, and Alex tries to set the type's period to 6 months without a reason, then with reason "Site records are held in the corporate archive" but no acknowledgment
- **Then** `retain_until` reads 2028-03-10; the first answers 422 `retention_below_floor`; the second answers 409 `retention_acknowledgment_required` "A person with the right to acknowledge a retention floor must approve a shorter period." and nothing changes

### SAF-68-AC3: Acknowledged shorter period applies from the approval date only

- **Given** the pending request of AC2 and Dana Ortiz holding `retention.acknowledge_floor`
- **When** Dana acknowledges on 2027-04-01 and the report is read
- **Then** permits cancelled from 2027-04-01 get a 6 month stamp, CS-0031 keeps 2028-03-10 (a stamp is never lowered), the banner reads "Shorter than the source floor, acknowledged by Dana Ortiz on 2027-04-01", and `records.retentionfloor.acknowledged` was written; a user without the verb answers 403 `retention_acknowledge_forbidden` "You need the right to acknowledge a retention floor."

### SAF-68-AC4: Hot work under a covered process, and none stated types keep (matrix M2)

- **Given** a hot work permit HW-0102 under a covered process, open, and a PPE hazard-assessment certification signed on 2027-02-01
- **When** HW-0102 is closed on 2027-03-15 and the certification's retention status is read, and a legal hold is placed on HW-0102 followed by a purge attempt
- **Then** HW-0102 is unstamped while open, then stamped with a 1 day period from 2027-03-15 and the licensee setting applies afterward; the certification shows "No period stated by the source; kept until you set one" and no stamp; the purge on the held record is refused

### SAF-68-AC5: A version 2 floor lands for new records only

- **Given** content version 1 with a 12 month floor on the confined-space permit and content version 2 raising it to 24 months, and a version 3 lowering it to 6 months
- **When** the loader applies v2 on 2027-07-01 and then v3
- **Then** v2 is accepted and new cancellations are stamped 24 months while CS-0031 stays at 2028-03-10; v3 is refused with 422 `pack_floor_lowered` naming "confined_space_permit" and nothing is written

### SAF-68-AC6: Tenant isolation with negative control (matrix M3)

- **Given** the policies, acknowledgments and holds of Alpha, and an Administrator of Bravo
- **When** Bravo reads `GET /records/retention/acknowledgments`, the retention status of an Alpha record id and places a hold on it
- **Then** the report shows no Alpha row and the id and hold calls answer 404 with the same body as an unknown id; NC1 Alex reads Alpha's report (200) and NC2 Alex places a hold on an Alpha record (201)

### SAF-68-AC7: Audit in the same transaction (matrix M4)

- **Given** an acknowledgment with the audit writer forced to fail
- **When** Dana acknowledges
- **Then** the response is 500, the acknowledgment row is not `applied` and no stamp rule changes; with the writer working the row and `records.retentionfloor.acknowledged` commit together

### SAF-68-AC8: Hold, export and packet follow every type (matrix M5)

- **Given** one record of each registered Safety type in Alpha
- **When** the matrix test places a legal hold, runs the single-record export and requests the audit packet (SAF-69) for each
- **Then** each hold is accepted, each export contains the record, its addenda and signatures where they exist, and each packet kind that applies includes it; a type that fails any step fails the test by name

## Out of scope here

The retention periods themselves are for counsel (F1 open item, S30); no number beyond the two source-stated floors is shipped.

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- A shorter retention needs a holder acknowledgment for Safety pack types (F913, F923 - other packs keep PEN-15); permit record types offered and held (F938); pack types hidden from the caller are left out of the record-type list (F1027). SAF-19 AC5 test amended (C-21).
