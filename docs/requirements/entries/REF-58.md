---
id: REF-58
title: "Disposal and retirement record; retire refuses until each open clock has a decision"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-58 (S84 84.106(l)(1), (l)(2); S84 84.102 'Retire'; AST-15; AST-16; PMS-14); grounding G4 (REF-58)"
tag: PARTIAL
decisions: ["RR22", "RR30", "RR1", "RR3", "Run 13 FL5", "Run 13 FLT-17"]
owner-overlap: "REF-64 retention (R6, anchors the retirement date), REF-59 stamps (R6), K2 RetireAsync open-episode guard (R7, shares the hook), REF-05 effective-dated attributes (R1), REF-12 recovery transactions (R2), REF-52 and REF-43 to 47 clocks (found by the widened guard)"
screens: ["Retire dialog (existing, extended)", "Appliance retirement and disposal record (refrigerant/appliances/:id/retirement)"]
components: ["IRetireGuard / pack_config.retire_guards", "RegulatedClockDisposalGuard widened", "RegulatedPmCycleGuard", "asset_disposal_decision CHECK relaxation (M260)", "appliance_retirement_disposal record type", "PackRecordEffects set_attribute (source_retire_date)", "GET /assets/{id}/retire-blockers"]
---

# REF-58 - Disposal and retirement record; retire refuses until each open clock has a decision

## Requirement

**Disposal and retirement record.** A disposal records the refrigerant removed, the person, the date and the parts, and the date the circuit was rendered unusable (the source's "retire"). Retiring or disposing of an appliance with open clocks needs a recorded decision for each (PMS-14, AST-16).

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.106(l)(1), (l)(2); S84 84.102 "Retire"; AST-15; AST-16; PMS-14 [V]

Open question (F5 file): the asset status "retired" is not the same as the source's "retire" (CG12)

## Grounding

Tag: PARTIAL. RR22: `RetireAsync` and the children retire loop call an additive `retire_guards` hook (the Run 13 `IDisposalGuard` runs only in `DisposeAsync` today); the regulated-clock query is widened to clocks hanging from review tasks on pack records; the source-retire date is a FIELD on the retirement record, stored as the attribute `source_retire_date` (NOT `Asset.RetiredAt`, which `ReactivateAsync` clears); retention anchors `asset.attribute:<code>` and `pack_record.field:<code>`.

- Run 13 pattern: `IDisposalGuard` (`ClassPackConfigContracts.cs:250-262`), class `pack_config.disposal_guards` (`:20,50`), `AssetDisposalService.BlockersAsync/RecordAsync` (`AssetDisposal.cs:17-80`), `DisposeAsync` (`AssetService.Status.cs:337-420`: guard check `:380-395`, 409 `disposal_blocked`, `assets.disposal.blocked`, `OnDisposedAsync` closes decided clocks), table `app.asset_disposal_decision` (M212: composite PK, FORCE RLS, append-only, `blocker_kind IN ('clock','out_of_service','out_of_service_order')`), `RegulatedClockDisposalGuard` (`RegulatedClockDisposalGuard.cs:13-45`: clocks with `subject_kind 'asset'` or on a work order of the asset only).
- Status vocabulary: `AssetStatuses` (`AssetContracts.cs:4-14`): in_service, out_of_service, standby, mothballed, retired, disposed; `retired_at` stamped for retired and disposed (`ck_asset_retired_stamped`, M008:351); `RetireAsync` (`:166-205`) with reason list, effective date, children `block|retire|detach`, audit `asset.retired`; `RetireOneAsync` (`:244-253`).
- Retention anchors built: `asset.retired`, `asset.disposed` (`RetentionAnchors.cs:22-23,116-118`), `pack_record.field:<code>` (`:35-37`, M217), relation `pack_record.asset` (`:28`). PM instances of a retired asset stop, history kept (`PmGenerator.cs:177`).
- G5 finding F5-REF-64-1: `ReactivateAsync` sets `RetiredAt = null`, so the source-retire date must be its own stored date.

F5- findings (G4):
- F5-REF-58-1: CG12 is mostly STALE; the source's "retire" is a DATE ON A PACK RECORD (`circuit_unusable_date`), never `RetiredAt`.
- F5-REF-58-2 (gap, Tier 1 candidate): `RetireAsync` does NOT call any guard; only `DisposeAsync` does. The acceptance "the retire action lists open clocks and refuses until each has a decision" is not met by the Fleet guard, and a parent retire with `children: retire` retires appliances through `RetireOneAsync` with no guard (`:219-222`).
- F5-REF-58-3 (gap): the regulated clock guard misses clocks that hang from a review task on a pack record (`:21-27`), which is exactly the shape of the repair, verification, plan, request and alert clocks (M220 note 1); also fixes the Fleet roadside copy-delivery clock.
- F5-REF-58-4: decision rows are keyed per blocker with only three blocker kinds; open regulated PM cycles (PMS-14, AST-16) have no blocker kind: one disclosed relaxing migration (M260; M212 stays frozen).
- F5-REF-58-6: retire for a pack class has no verb gate today (`EnsureEditableAsync` only): class `action_verbs.retire`.
- Added by this spec: retire is reversible (`ReactivateAsync`), so a decision may leave a clock open (`kept_open`) instead of closing it; decisions are `closed_with_reason`, `ended_by_owner_change`, `kept_open`.

## Design

- Content: asset classes `refrigerant_appliance` and `refrigerant_ald` get `pack_config.retire_guards [open_regulated_clock, open_regulated_pm_cycle]` and `action_verbs {retire, dispose}` (additive keys; `assets.assetclass.pack_config_updated`); record type `appliance_retirement_disposal` (regulated, lock on signing, `requires_verb refrigerant.create`) with the layout of spec 2.4: `performed_by`, `performed_on`, `parts`, `circuit_unusable_date` (not future), entries `removal` (`transaction_id` must be a R2 recovery or disposal-removal transaction of this appliance, not reversed; quantity and date prefilled and read-only), `no_removal_reason` (required when no removal entry), `on_lock set_attribute source_retire_date`, `on_addendum` correction rewriting the attribute as a correction; attribute `source_retire_date` (date, effective-dated, protected, written only through the effect); retention policy anchored `pack_record.field:circuit_unusable_date`.
- Glue (generic): `IRetireGuard` list resolved from the class `retire_guards`, called in `RetireAsync` BEFORE any change under `FOR UPDATE` on the asset row, and in the `RetireOneAsync` children loop for every child before any child changes (all or none); 409 `retire_blocked` with the blockers; K2 (open episode, R7) shares the hook and runs after these guards; `RegulatedClockDisposalGuard` query widened to clocks whose review task subject is a pack record of the asset; new `RegulatedPmCycleGuard` (code `open_regulated_pm_cycle`, kind `pm_cycle`); `OnRetiredAsync` closes clocks decided `closed_with_reason` or `ended_by_owner_change`, leaves `kept_open` running.
- Decisions: `POST /assets/{id}/disposal-decisions` gains `forAction` (`retire` or `dispose`), kind `pm_cycle`, decision `kept_open`; gated by the class verb of the action and `EnsurePersonForActionAsync`; unique per (blocker kind, blocker id) as built; immutable.
- Read: `GET /assets/{id}/retire-blockers` lists the blockers (kind, id, label, decided) for the dialog before the click.
- Source-retire date: the signed record writes `source_retire_date` on the appliance as the signing person (edit kind changed, effective date the date); an addendum correcting the field writes a `correction` (PEN-17 recompute); `Asset.RetiredAt` is never read for the source rule, and reactivation keeps the attribute.
- Advisory: the retire dialog shows "no retirement and disposal record signed yet" with a link; it does not block (the record is the customer's evidence).
- Audit: new `assets.retire.blocked` (own transaction), `records.packeffect.applied`; reused `assets.disposal.decision_recorded` (payload forAction), `asset.retired` (payload decision ids), `records.attribute.changed` and `.corrected`, `assets.assetclass.pack_config_updated`.
- Permissions: class verb `retire` (`refrigerant.approve` by the shipped mapping) plus `assets.edit`; record `refrigerant.create`.
- Retention: the retirement record anchors on its field; R6 sets the floor (three years after the source-retire date). Migrations: M260 relaxing the two CHECKs of `app.asset_disposal_decision` (disclosed).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a unit is "retired" in the books months before the refrigerant is pulled; the date that matters is the day the circuit was made unusable, and the weight pulled out sits in the recovery records [INF].
- Walter Fontaine [SME]: retention runs from that date, so it must not move when someone reactivates an asset; the open clocks must not vanish silently with the asset [INF].
- Anil Raman [SME]: retire is reversible in the asset model; closing a regulated clock on a reversible action needs a "keep open" choice [INF].

## Acceptance

### REF-58-AC1: retire lists open clocks and refuses until each has a decision (source acceptance)
- **Given** Alpha, appliance RC-204 with an open repair clock (review task on exceedance EX-2027-007), an open plan clock, and an active regulated inspection PM cycle, and Hannah Pruitt with `assets.edit` and the class verb `retire`
- **When** Hannah calls `POST /assets/{RC-204}/retire`, then records decisions (reason 10 to 500 characters) for the two clocks and the PM cycle, then retries
- **Then** the first call is 409 `retire_blocked` listing the 2 clocks and the PM cycle with labels, `assets.retire.blocked` is written in its own transaction and nothing changed; after the three decisions the retire succeeds, `asset.retired` carries the decision ids, clocks decided `closed_with_reason` are closed with that reason, and a clock decided `kept_open` keeps running

### REF-58-AC2: parent retire with children is all or none
- **Given** equipment asset HV-9 with appliances RC-204 (blocked by an open clock) and RC-205 (clear), and `children: retire`
- **When** Hannah retires HV-9
- **Then** 409 `retire_blocked` names RC-204 as the blocking child, neither appliance nor HV-9 changed, and after RC-204's decision all three retire in one transaction

### REF-58-AC3: the source-retire date is its own attribute, kept after reactivation
- **Given** a locked `appliance_retirement_disposal` for RC-204 with `circuit_unusable_date` 2027-05-10 and two removal entries linked to recovery transactions of 61.500 lb and 3.250 lb
- **When** the record is signed on 2027-05-12, the appliance is retired on 2027-05-12 and reactivated on 2027-08-01
- **Then** the attribute `source_retire_date` is 2027-05-10 with history, `Asset.RetiredAt` was cleared by the reactivation but the attribute and the retention anchor (`pack_record.field:circuit_unusable_date`, three years later 2030-05-10) are unchanged, and `records.packeffect.applied` and `records.attribute.changed` were written in the signing transaction

### REF-58-AC4: removal entries are checked against the transactions
- **Given** a draft retirement record
- **When** a removal entry names a transaction of another appliance, a reversed recovery, an addition, or a transaction id of organization Bravo, and a record with no removal and no reason
- **Then** each is 422 (`transaction_not_for_appliance`, `transaction_reversed`, `transaction_wrong_type`; the Bravo id is 404), and the empty one is 422 `no_removal_reason`; a removal quantity is read-only from the transaction and shown to four decimal places

### REF-58-AC5: correction by addendum
- **Given** the signed record of AC3 with the wrong `circuit_unusable_date`
- **When** a person adds an addendum correcting it to 2027-05-08 with reason "tag date, not pull date"
- **Then** the original stays visible, the attribute gets a `correction` value (`records.attribute.corrected`), the retention anchor moves to 2027-05-08, and a reopen of the record is 409 `record_locked`

### REF-58-AC6: person-only and verbs (negative)
- **Given** a user with `assets.edit` but not the class verb, a rule action, an AI session, and Bravo's administrator
- **When** each calls retire, records a decision, or signs a retirement record for Alpha's RC-204
- **Then** the verb-less user is 403, the rule and AI attempts are 403 `regulated_action_person_only`, Bravo gets 404 with the same body as a missing id; NC1 (Hannah retires a clear appliance, 200), NC2 (Hannah records a decision, 201)

### REF-58-AC7: concurrency and the widened guard
- **Given** two requests retiring RC-204 at the same moment, two decisions for the same clock, and the Fleet roadside copy-delivery clock of a vehicle
- **When** they run
- **Then** the row lock serializes the retires (one succeeds, one is 409 terminal or `retire_blocked`), the second decision for the same blocker is 409 `decision_exists` with no second row, the Fleet clock now blocks a vehicle disposal until decided (regression test updated and disclosed), and a failing audit writer rolls back the retire

## Deferred

K2 (open-episode guard on retire, R7); the retention floor and the appliance-level policy (REF-64, R6); a mandatory retirement record before dispose (advisory only here); the PM cycle decision text on the PM history screen.
