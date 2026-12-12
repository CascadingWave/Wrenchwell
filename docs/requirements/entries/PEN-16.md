---
id: PEN-16
title: "Retention anchors (data shape hook)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: "run3, run9"
slice: "S2 hook; K (Run 9 R2 amendment)"
round: "R2"
status: Resolved
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md (Module K hooks); Module K PEN-16 (1a-S); decision PK8; CG-12; Addendum v1 D17, D18"
parent: "PEN-16 (Module K). Build the data shape now with own-event evaluation only; linked-record anchors deferred to Run 9."
decisions: ["Addendum D17", "Addendum D18", "BR D10", "BR D10a", "PK7", "PK8", "Run 9 Addendum D20", "Run 9 Addendum D28"]
owner-overlap: "WOM-49 retention per record type, PEN-13 registry, WRQ-07 spam retention, AST-15 disposal date (not in scope)"
screens: []
components: []
---

# PEN-16 - Retention anchors (data shape hook)

## Requirement

Full source text: "**Retention anchors.** The retention period can start from a named event on the same or a linked record: signed, closed, **disposal date** (AST-15), **end of a role**, **use discontinued**, or the **later of two** such dates. **Acceptance:** a vehicle record retained \"6 months after disposal\" is not purgeable before that date, whatever its own date"

Run 3 cheap form (Addendum D17): a structured anchor on the retention policy instead of a bare event name: `anchor_kind` (own_event, linked_record_event, later_of) and `anchor_expr` (event name, linked relation, second event). Only own_event is evaluated: S2 records use `closed` for work orders and `created` for requests and comments; the other kinds are parsed and stored but refused for evaluation so a later pack row needs no migration. Stamps compute `retain_until = anchor_date + period`.

REUSE: Retention module policies with `TriggerEvent`, versioned policies, stamps and legal holds, screens SCR-AUD-005 to 009 [V grounding_B2 0.1]. NET-NEW: one nullable column pair on the policy table (additive). Permission area: audit/records (existing). RS: retention.

Decision (conservative, fail keep, consistent with D10a): an anchor kind the engine cannot evaluate never makes a record purgeable; the stamp reads "eligible: never" and the policy screen shows a warning. A legal hold wins regardless of anchor. Spam requests use anchor created with the admin-set period (30 days default, Addendum D18).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: an unrecognized anchor must keep the record, never release it [V grounding_B2].
- Priya Nair [SME]: purge is the dangerous direction; every purge decision is audited with the policy used [INF].
- Shape change later is a migration of policies and stamps; hence the shape now [V].
- Disposal-date anchors need AST-15 and are [U] for this run.

## Acceptance

### PEN-16-AC1: Own-event anchor computes retain-until

- **Given** a Closed work order and a policy with anchor closed and 3 years
- **When** the stamp is computed
- **Then** retain_until is closed_at plus 3 years and the record shows "running" until then

### PEN-16-AC2: Unevaluable anchor keeps the record (negative)

- **Given** a policy with anchor kind later_of or linked_record_event
- **When** the stamp is computed and a purge run is attempted
- **Then** the stamp is "eligible: never", the record is not purged, and a warning shows on the policy screen

### PEN-16-AC3: Legal hold wins

- **Given** a record past its retain_until with a legal hold
- **When** the purge job runs
- **Then** the record is held and nothing is deleted, and the skip is audited

### PEN-16-AC4: Policy change is audited and tenant-scoped

- **Given** an administrator changing a policy anchor, and an organization B administrator
- **When** the change is saved and B lists policies
- **Then** `records.retentionpolicy.updated` records old and new anchor, and B sees only B's policies

### PEN-16-AC5: Spam request retention

- **Given** a request dispositioned as spam and the 30 day default
- **When** the retention job runs before and after day 30
- **Then** the record is kept before, purged only through the retention engine after, and the audit rows remain

## Out of scope here

Linked-record and later-of-two evaluation, disposal date (AST-15), end-of-role anchors (Run 9).

## Open questions

- Spam period default 30 days is a lean (R-10), reversible by the administrator.

## Test notes

backend: stamp computation table with fake clock, refusal of unevaluable kinds. api: 404 across organizations. Isolation tests for the new columns' table already covered.

## Run 9 amendment

Round R2 (K2). Status reopened: Run 3 built the data shape and evaluated only `own_event`; `later_of` and `linked_record_event` are parsed, stored and never evaluated (the stamp reads 9999-12-31). Earlier text above is kept unchanged. Source: K file row PEN-16 (Must, 1a-S), CG-12; F2 CG5, F4 FG1, F5 CG12; FDA-50; FLT-21, 47, 51; REF-58, 64. Decisions: Addendum D20 (RS), D28; PK7, PK8. Open question in K: none.

### Remaining work

1. Evaluate the anchor kinds: signed, closed, disposal date (AST-15), end of a role, use discontinued, and the later of two, on the same record or on a linked record.
2. A resolver `IRetentionAnchorResolver` in `Retention.Contracts` with one implementation per anchor source, registered by name in core code. A pack chooses sources and relations as data; it cannot add a new source without a core change (this is the stated limit of "data not code" for anchors).
3. Three additive columns on `rules.retention_policy`: `anchor_event_b text`, `anchor_link_relation text`, `anchor_link_relation_b text` (PEN-15 adds two more columns to the same table, the floor). CHECK: `anchor_kind = 'linked_record_event'` needs a relation; `later_of` needs `anchor_event_b`.
4. The stamper writes a stamp only when every anchor date exists; until then the record has no stamp and is not purgeable.
5. A daily Worker pass (the existing retention eligibility run, `RetentionService.RunEligibilityAsync` line 302, extended) resolves pending anchors and stamps them.

### Grounding (Run 9)

Tag: PARTIAL. REUSE: the policy columns `anchor_kind` and `anchor_event`, the stamper, the follows mechanism, `asset` retired trigger (the appliance own-event case of PK7 already works). NET-NEW: the resolver, the source and relation registry, the second-event columns, the deferred stamp pass.

- `M032_RetentionRecordTypes.sql:21-25` anchor columns and `ck_retention_policy_anchor_event_required`; entities `Wrenchwell.Data/HandWritten/RetentionRecordTypes.cs:13,19` (`RetentionAnchorKinds.IsEvaluated(kind) => kind == OwnEvent`).
- `RetentionService.cs:77` `RetentionStamper.Until` returns `NeverEligible` (`DateOnly.MaxValue`, line 69) for kinds not evaluated; `StampAsync` line 17 and 22 take one `triggerOccurredAt` from the owning module (28 call sites, for example `AssetService.Status.cs:146,237`).
- Monotonic stamp trigger `rules.tg_retention_stamp_monotonic` (`M006_RetentionRulesConfiguration.controls.sql:3`) refuses a decrease of `retain_until`; `retain_until date NOT NULL` (`M006...generated.sql:153`).
- Delete guard refuses when there is no stamp: `M001_Foundations.sql` guard text "record is inside its retention period or not stamped" (requires status `eligible_kept` and `retain_until < current_date`). So "no stamp" is already a safe state.
- Asset disposal: audit `asset.disposed` at `AssetService.Status.cs:239`; the asset stores `RetiredAt` for retired and disposed.
- Tests today: `tests/Wrenchwell.Tests.Integration/Run3/RetentionAnchorTests.cs`; policy screen warning `PolicyView.AnchorWarning` (`RetentionService.cs:127`).

SAF findings (all five): SAF-16a column names differ from the entry text (`anchor_event`, not `anchor_expr`; no structured second event or relation). SAF-16b the catalog `trigger_event` CHECK has no signed, disposed, role-ended or use-discontinued; event names are the module's choice at the `StampAsync` call, not data. SAF-16c design trap: a sentinel stamp (9999-12-31) can never be lowered by the monotonic trigger. SAF-16d "disposal date" is the asset `RetiredAt` (status disposed); other records of a vehicle are not linked to the asset by the stamper. SAF-16e the appliance retire anchor (PK7, AM-15) is already `asset` trigger `retired` (`system-seed.json:152`).

Conflict note (no ruling changed): the grounding report suggested relaxing the trigger for one downward correction from the sentinel. Addendum D20 keeps the monotonic trigger, so this entry avoids the sentinel altogether: no stamp is written until the anchors exist (stamps only ever rise). A stamp already written as 9999-12-31 by Run 3 behaviour (if any exist) stays kept; this is conservative, listed as an open check for the Developer.

### Design

- Anchor sources (core registry, names are values of `anchor_event`): `closed` and `created` (own, as today), `pack_record.closed` (`app.pack_record.closed_at`), `pack_record.signed` (latest `app.record_signature.signed_at`), `asset.retired` and `asset.disposed` (asset `RetiredAt` by status), `qualification.ended` (needs the R4 column `ended_on`) and `asset.use_discontinued` (needs the R5 mothballed status). A source whose backing column is not yet built is `unavailable`: a policy naming it is refused at save (422 `anchor_source_unavailable`), never silently kept.
- Link relations (core registry, values of `anchor_link_relation`): `pack_record.asset` (`app.pack_record.asset_id`), `work_order.asset` (`work_order_asset`; with several assets the date is complete only when all have the event and the value is the latest). The record types follow the registered relation; no new table.
- Stamping: `later_of` = the later of the two dates, only when both exist; `linked_record_event` = the linked record's event date; `retain_until = anchor date + period` using `RetentionStamper.RetainUntil`. A stamp may later be raised (a corrected anchor), never lowered (trigger kept).
- Worker: the daily retention pass lists registered types whose policy has an anchor other than own_event and whose records have no stamp, resolves them, and inserts the stamp with `ON CONFLICT` on `uq_retention_stamp_record` (idempotent). It also re-resolves complete stamps and raises them if the anchor moved later.
- Endpoint: `GET /records/retention/pending-anchors` (records.view): records with no stamp, with the missing anchor named. Existing policy propose route (records area, administer verb as built) validates source availability.
- Audit events: `records.retentionstamp.anchored` (old and new retain_until, policy id, anchor dates), constant in `RetentionEvents`/catalog; the existing `records.retentionpolicy.updated` carries the new anchor columns.
- Retention record type: no new record type; stamps are in `rules.retention_stamp`.
- Screens: policy form and list on SCR-AUD-005 and a "Pending anchors" tab on the retention status screen SCR-AUD-007 (existing list pattern).
- RS: retention (purge is the dangerous direction; fail keep), audit.

### SME lens notes (Run 9, AI lenses, no legal or compliance sign-off)

- Walter Fontaine [SME]: "6 months after disposal" must not depend on the vehicle record's own date; until the disposal exists the record has to stay.
- Priya Nair [SME]: a source that cannot be evaluated must be refused when the policy is saved, so an administrator does not believe a rule is in force when it is not.

### Acceptance (Run 9)

#### PEN-16-AC6: vehicle record kept until six months after disposal
- **Given** a registered type `test_pack_vehicle_service` with policy `linked_record_event`, relation `pack_record.asset`, event `asset.disposed`, 6 months; record "VS-0007" created 2025-02-01 and closed 2025-02-03 on asset TRK-14 (not yet disposed)
- **When** the retention pass runs on 2027-06-01, then TRK-14 is disposed on 2027-06-30 and the pass runs on 2027-07-01, then a purge is attempted on 2027-12-15 and again on 2028-01-02
- **Then** on 2027-06-01 there is no stamp and the record is listed under pending anchors; on 2027-07-01 a stamp exists with retain_until 2027-12-30; the purge on 2027-12-15 is refused ("delete refused: record is inside its retention period or not stamped"); on 2028-01-02 the stamp status is eligible_kept and the record can be purged only by an approved purge policy

#### PEN-16-AC7: later of two dates, audit in the same transaction
- **Given** a policy `later_of` with `pack_record.closed` and `pack_record.signed`, 2 years, and a record closed 2026-05-10 and signed 2026-06-20
- **When** the pass runs on 2026-06-21
- **Then** retain_until is 2028-06-20 (the later date plus 2 years), exactly one `records.retentionstamp.anchored` row exists with old value empty and new 2028-06-20, and if the audit write fails the stamp is not stored; a second record closed 2026-05-10 and never signed has no stamp

#### PEN-16-AC8: unavailable source refused at save (negative)
- **Given** the Run 9 state where the R4 qualification column does not exist yet
- **When** an administrator saves a policy with anchor event `qualification.ended`, and another with kind `linked_record_event` and no relation
- **Then** the first is 422 `anchor_source_unavailable` ("The anchor event qualification.ended is not available yet."), the second is 422 `anchor_relation_required`, no policy row is stored, and a stamp written as 9999-12-31 before this run (if any) is unchanged

#### PEN-16-AC9: stamps rise, never fall
- **Given** the stamp of AC6 (retain_until 2027-12-30)
- **When** the disposal date of TRK-14 is corrected to 2027-06-01 and the pass runs, and then corrected to 2027-08-31 and the pass runs
- **Then** after the first correction retain_until is still 2027-12-30 (not lowered; no error, no audit row), after the second it is 2028-02-29 with an `anchored` row holding old 2027-12-30 and new 2028-02-29

#### PEN-16-AC10: tenant isolation with negative control
- **Given** Alpha's pending record "VS-0007" and an administrator of organization Bravo
- **When** Bravo calls `GET /records/retention/pending-anchors` and `GET /records/retention/pending-anchors?recordId=<VS-0007 id>`
- **Then** the list holds none of Alpha's rows and the second call answers 404 (same body as an unknown id); the negative controls read the same list as an Alpha administrator (1 row) and write an Alpha stamp as the owner context

#### PEN-16-AC11: concurrent and repeated passes, legal hold
- **Given** two Worker instances running the pass at the same moment, and a record under legal hold placed 2027-12-01
- **When** both resolve the AC6 record, and a purge run happens on 2028-01-02
- **Then** exactly one stamp row and one `anchored` event exist, and the held record is not deleted and the skip is audited as in PEN-16-AC3

### Deferred

- Sources `qualification.ended` (R4, PEN-29) and `asset.use_discontinued` (R5, PEN-38) are registered but `unavailable` until those rows build the backing columns; the Developer of those rows flips them to available. Reason: the data does not exist yet.

## Resolution (Run 9 R2)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 024c545 (QA, before the code) and e0b5d4c (attribute list); code 677f34a (M089-M094, pack records, record signature, levels, retention floor and anchors, attributes and zone corrections, pack transaction types), 63b70ef (test repairs at their cause, K579), e0b5d4c (screens), the close-out commit after it (attribute list, sweep link).
- Suites: unit 2211/2211; structural full 1213/1214 then the one red (route sweep link) fixed and 90/90 re-run; integration Run9 408/408, broad slice (retention, records, signatures, closeout, addenda, export, inventory, stock, site schedule, assets, isolation, identity, grants, provisioning) 2186/2187 (R9-F1 pre-existing, order-dependent); frontend unit 1842/1842; E2E run9-r2 4/4 three times (first pass 4/4 after the spec and attribute-list fixes), @phone pass, run9-r1 3/3, route sweep 2/2, chains records-r2, assets-r4, run5-r1 21/21; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- This entry: Run 3-style anchored policies without the new columns stay never eligible (kept); work-order linked anchors are unstamped (kept), K581.
