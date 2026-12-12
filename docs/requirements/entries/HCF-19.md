---
id: HCF-19
title: "Impairment record on a location (sprinkler or other life-safety system shut down)"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-19 (H-C); grounding G3 (HCF-19); Addendum HR5"
tag: REUSE
decisions: ["HR5", "HR15", "HR29", "HR30", "D4", "D10a", "Run 12 S-series person-only guard"]
owner-overlap: "HCF-20 (clock and limit), HCF-22 (response), HCF-24 (restoration), HCF-25 (elapsed), HCF-26 (prompt opens it), HCF-29 (offline replay), HCF-11 (R1 classes), HCF-51 (R3 switch-off blocker), HCF-40 (R4 packet reads it)"
screens: ["healthcare/impairments/new", "healthcare/impairments/:id"]
components: ["record type hcf_impairment (layout v1, regulated)", "HcfImpairmentService (POST /healthcare/impairments, GET /healthcare/impairments/{id})", "IKeyedPackRecords.GetOrCreateAsync with source_ref", "IReviewClockStarter (review task template hcf.impairment_clock)", "RegulatedActorGuard", "permission area healthcare"]
---

# HCF-19 - Impairment record on a location

## Requirement

**Impairment record.** A record type "life-safety impairment" with: system (a sprinkler system asset; other life-safety systems allowed as licensee-defined types), building or portion affected (a location, any level of the location tree), reason, start (occurred-at and recorded-at), end (occurred-at and recorded-at), computed elapsed duration (HCF-25), linked work orders, response (HCF-22), restoration sign-off (HCF-24). The record is not an asset status. Acceptance (F6): given a sprinkler zone is shut at 08:00, when a user opens an impairment for the east wing with start 08:00, then the record shows "open" and a running duration. Priority: Must (Pack-1). Source: 42 CFR 482.41(b)(8) ("the building or portion of the building affected"); WOM-42, WOM-52, AST-01. Open question: can one shutdown affect several portions that restore at different times (answer in this build: one record per portion, HD2).

## Grounding

Tag: REUSE (pack record machinery). Source: G3 HCF-19, re-verified on main 09ddf9dd.

- `app.pack_record` has `asset_id` AND `location_node_id` (`Data/Migrations/Sql/M089_PackRecords.sql:41-42`, FK :62, index :67). F6 core gap HG4 ("no core record for a location impairment") is stale.
- `CreatePackRecord(RecordTypeCode, SiteId, AssetId, LocationNodeId, Title, Fields)` (`Retention.Contracts/PackRecordContracts.cs:185`); the location must belong to the site, any tree level (`Retention/PackRecordService.cs:210`).
- Occurrence M215: `occurred_at, late_entry, late_reason`, write-once (`M215_PackRecordOccurrence.sql:23-37`); layout `occurrence` block applied by `OccurrenceAsync` (`PackRecordService.cs:303-335`): future beyond the tolerance is 422, late beyond the margin needs a reason. Recorded-at is the DB clock.
- Regulated record seals on close and takes addenda only (`M089:49,57,117-148`); non-person actors are refused (`SharedKernel/RegulatedActorGuard.cs:12-26`).
- Keyed create with a write-once `source_ref` (`M236_PackRecordSourceRef.sql`; pattern `Refrigerant/ExceedanceService.cs:119-120`).
- Switch gate `IPackActivityGuard.EnsureActiveAsync` (`Config/PackSwitchGuards.cs:48-68`).
- Pack code is `healthcare` (`Data/Seed/system-seed.json:21`); the permission area `healthcare` does not exist yet (`Access.Contracts/AccessContracts.cs:163,187-191,257`).

## Design

- Record type `hcf_impairment`, `regulated: true`, `pack_code: healthcare`; statuses `open`, `restored`, `closed`. Fields in spec 3.2: `start_at` (occurrence field), `reason` 10 to 500, `system_label`, snapshots `limit_hours_applied` and internal limit, `prompt_source`, and hook-written derived fields that no request may set.
- `asset_id` = the system asset (optional when `system_label` is given); `location_node_id` = the portion affected, required.
- `POST /api/v1/healthcare/impairments` (`healthcare.create`, operation id required): pack on, location in site, creates through `GetOrCreateAsync` with `source_ref` (`clientRecordKey` or `prompt:<id>`), starts the review task clock with start = `start_at` (HCF-20), audits `healthcare.impairment.opened`. Replay answers the same record, 200.
- One record per shutdown; several portions are several records (layout help text states it); no consistency check between the system asset's location and the portion (both shown).
- Closed records take addenda only. Rules, imports, sync, API keys and AI are refused with `healthcare.impairment.action_refused` written in its own transaction.
- Not-found and wrong-site both answer the same 404 body.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Life-safety lens (Walter Fontaine persona): a record opened late by the next shift must still count from the shutdown, so occurred-at, not recorded-at, is the start [SME]. Planner lens (Marcus Delacroix persona): do not make the technician fill a long form during an emergency; five fields are enough to open [SME]. The healthcare lens placeholder has no field experience.

## Acceptance

### HCF-19-AC1: open an impairment on a location
- **Given** Lakeview Regional (organization Alpha, synthetic), site North Campus (America/Chicago), location East Wing level 3, sprinkler asset SP-E3, the pack on, and Dana Ortiz with `healthcare.create`
- **When** Dana opens an impairment with system SP-E3, location East Wing level 3, reason "Zone valve closed for pipe repair", `start_at` 2027-06-15 08:00 and sends it at 08:04
- **Then** one record exists with status `open`, `asset_id` SP-E3, `location_node_id` East Wing level 3, `occurred_at` 2027-06-15 08:00 (site time), `late_entry` false, recorded-at 08:04, one running clock, the view shows "open" and a running duration, and `healthcare.impairment.opened` is audited with Dana's id

### HCF-19-AC2: opened by the next shift, late with a reason, counted from occurred-at
- **Given** the late margin setting is 60 minutes and the shutdown happened at 2027-06-15 06:00
- **When** Dana sends the create at 08:30 with `start_at` 06:00 and no `late_reason`, then again with `late_reason` "Found on shift change"
- **Then** the first call is refused 422 asking for the reason and nothing is stored, the second creates the record with `late_entry` true and `late_reason` stored, the clock starts at 06:00 (not 08:30), and the record shows elapsed 2 hours 30 minutes at 08:30

### HCF-19-AC3: replay and concurrency give one record
- **Given** a create with operation id OP-7 and `clientRecordKey` "dana-0615-a"
- **When** the same call is sent five times, two of them at the same instant from two devices
- **Then** exactly one record, one clock and one `healthcare.impairment.opened` row exist, and the other calls answer the same record with 200

### HCF-19-AC4: a non-person actor cannot create or end an impairment (negative)
- **Given** an API key, an automation rule, an import batch and a sync caller each acting for Alpha
- **When** each calls `POST /healthcare/impairments`, and each calls the status route with `closed` on Dana's record
- **Then** every call is refused (403 `regulated_action_person_only`), `healthcare.impairment.action_refused` is written in its own transaction with the actor type, no record or status changed, and no approval queue entry exists

### HCF-19-AC5: tenant isolation with a control
- **Given** Alpha's impairment, Nadia Cole (administrator of organization Bravo) and Ravi Menon scoped to site South Campus only
- **When** each reads and posts a response on the Alpha North Campus record
- **Then** both get 404 with the same body and nothing changes; control: Dana at North Campus reads it, 200

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
