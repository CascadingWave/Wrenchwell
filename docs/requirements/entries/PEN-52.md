---
id: PEN-52
title: "Pack switch-off block (open permits, regulated clocks, pending signatures, open holds)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R7"
status: Resolved
source: "Module K PEN-52 (Should, Run 2); CG-43; F3 CG14; REC-04; HCF-51; core PLT-12 (Module H line 36); grounding K6 section PEN-52"
tag: PARTIAL
decisions: ["Addendum D23", "Addendum D1", "Addendum D17", "Addendum D6", "Addendum D28", "RS ruling (D23 switch-off block)"]
owner-overlap: "PLT-12 pack switches (Closed, Run 1; AM-09 amends it), PEN-37 holds, PEN-14 and PEN-20 signature requirements and pending state, PEN-34 permits, PEN-04 regulated clocks, WOM-52"
screens: ["frontend config packs (features/config/packs.ts)"]
components: []
---

# PEN-52 - Pack switch-off block (open permits, regulated clocks, pending signatures, open holds)

## Requirement

Full source text: "**Pack switch effects.** Switching a pack off (PLT-12) is also blocked while **signatures are pending** or **holds are open**; the message lists them. Switching a signing rule on or off never changes a record already signed". Priority Should (Run 2). Source rows CG-43; F3 CG14; REC-04; HCF-51. Decision: none.

Core PLT-12 text this builds on (Module H, line 36): "While **open permits** or open regulated clocks exist under the pack, the switch is blocked until each is closed or reassigned, and the change is logged with who and why".

## Grounding

Tag: PARTIAL, and the base PLT-12 block is itself not built. REUSE: `PackSwitchService` (dated `app.pack_switch` rows, reason, scope, site override, audit `pack_switch.changed`), the config route and screen. NET-NEW: the whole block (open permits and open regulated clocks as well as pending signatures and open holds), its listing, its audit row, its API.

- `PackSwitchService.SetAsync` (`Wrenchwell.Modules.Config/PackSwitchService.cs:39-81`) validates reason, scope, state, site; it closes the current row and inserts a new one. It queries no permit, clock or signature table (file read in full, 141 lines). Not found by `blocked`, `pack_switch_blocked`, `switch is blocked`.
- Entry `docs/requirements/entries/PLT-12.md` (Closed, Run 1) has AC1 to AC6 and none for a block; `PackSwitchTests.cs` covers AC 1, 2, 3, 5, 6.
- Data that can be checked: `app.work_order_permit` (M038:163, `status IN ('current','expired','cancelled')`), `app.work_order_clock.deadline_status` (M046:342) with `clock_template.regulated` (M046:196) and index `ix_work_order_clock_deadline_open` (M046:374), `app.signature.state IN ('signed','superseded')` (M038:43-71, no pending state), holds do not exist yet (PEN-37).
- A permit, clock or work order has no pack column; "under the pack" has to be derived.
- Only two modules consume `IsActiveAsync` (`AssetService.cs:333`, `AssetService.Detail.cs:115`) plus `SignInService.cs:197`.

SAF findings for this row:
- SAF-52a: K says switching off "is ALSO blocked", implying a block exists; it does not. AM-09 amends text only, this row delivers the whole block including permits and clocks.
- SAF-52b: "signatures are pending" needs a record awaiting a required signature (a slot, PEN-14 and PEN-20); `app.signature` has no pending state today, so the pending-signature blocker reads the pack record and slot data built in R2 and R3.
- SAF-52c: "Switching a signing rule on or off never changes a record already signed": `app.signature` rows are immutable by trigger pattern, consistent; no signing-rule switch exists yet (PEN-14 per record type). This row adds a test that a switch change leaves signed rows untouched.
- SAF-52d: `PackSwitchService` is scoped by site for overrides; each blocker must be evaluated per site (REC-04, HCF-51).
- Missing catalog row: `pack_switch.changed` (a literal in `PackSwitchService`) has no row in `docs/audit/event-catalog.md` (grounding K6 conventions). Part of this entry adds it (AM-09 task).

## Design

Ruling D23 (RS): pack switch-off is blocked while open permits, open regulated clocks, pending signatures or open holds exist, and the message lists them.

- Contract `IPackSwitchBlocker` in `Wrenchwell.Modules.Config.Contracts`: `Task<IReadOnlyList<PackSwitchBlock>> FindAsync(string packCode, Guid? siteId, CancellationToken)`; `PackSwitchBlock(Kind, RecordType, RecordId, Label, SiteId, Since)`. Kinds: `open_permit`, `open_regulated_clock`, `pending_signature`, `open_hold`. Implementations are registered by DI in the owning modules (Work for permits and clocks, the pack record module for pending signatures, Assets or the hold owner for holds); no pack-specific branch; discovery is by `IEnumerable<IPackSwitchBlocker>`. Registry-free: a pack adds data, not code (D1).
- "Under the pack": one additive nullable column `pack_id` (with org FK to the pack catalog) on `app.clock_template`, `app.permit_template`, `rules.record_type` and `app.hold`, in one new migration (number assigned at build; additive, disclosed; if an earlier round already added an equivalent column that column is reused). A null `pack_id` means core and never blocks. Pack seed content stamps it. Blockers: open permit = permit status `current` on a template of the pack; open regulated clock = clock in `running` or `extended` whose template has `regulated` true and the pack; pending signature = a pack record of a type of the pack with a required slot unsigned and the record not closed or cancelled; open hold = a hold of a type of the pack that is not released.
- Scope: switching off for a site checks that site; switching off at organization level checks every site whose effective state is currently on through the organization row (a site with its own override `on` is unaffected and not checked). Switching on is never blocked.
- `PackSwitchService.SetAsync` (when `State = "off"`): takes `SELECT ... FOR UPDATE` on the current `app.pack_switch` row for (org, pack, site scope); calls all blockers; when any item exists it returns a blocked result and changes nothing. Pack-owned record creation reads the effective state with `FOR SHARE` on the same row in its own transaction so a switch-off and a new permit cannot interleave (one waits for the other).
- Refusal: `409 pack_switch_blocked` with body `{message, counts: {open_permit, open_regulated_clock, pending_signature, open_hold}, items: [{kind, record_type, record_id, label, site_id, since}], truncated}`; the message reads "Cannot switch off <pack>: 2 open permits, 1 open regulated clock, 1 pending signature, 1 open hold. Close or reassign them first." (zero kinds omitted). At most 100 items are listed. Items at sites outside the caller's site grants are counted but not listed ("n more at sites you cannot see"), so the list is oracle-free (RS).
- Preview: `GET {config group}/{id}/switch-blockers?site_id=` (`configuration.view`) returns the same body without changing anything (used by the packs screen before the toggle).
- Audit: the refusal must survive the rolled back request, so the service returns the blocked result, writes `config.pack_switch.blocked` (pack, scope, site, counts, reason text given) and commits that row, then the endpoint maps it to 409. A successful switch writes the existing `pack_switch.changed` plus the config change log (unchanged). Both event names are constants in `ConfigEvents` (the literal `pack_switch.changed` is replaced by `ConfigEvents.PackSwitchChanged = "pack_switch.changed"`, the legacy two-segment name kept) and both have rows in `docs/audit/event-catalog.md` (the `pack_switch.changed` row is the previously missing one).
- Signed records: no code in the switch path touches `app.signature` or `app.record_signature`; the signed rows and hashes stay as they were.
- Permission: the existing `configuration` area route (`ConfigEndpoints.cs:88-91`); no new verb. Retention: no new table. RS: signatures, holds, isolation, audit.
- Screen: the existing packs screen shows the refusal message and the listed items with links (list/detail pattern).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine (AI lens) [SME]: turning a pack off with a lockout permit open would leave a live hazard without its rules; the block must name each open item so someone can close it [INF].
- Priya Nair (AI lens) [SME]: the refusal must not tell an administrator about records at sites they cannot see beyond a count [INF].

## Acceptance

### PEN-52-AC1: Block lists open permits, regulated clocks, pending signatures and holds

- **Given** the Safety fixture pack is on for organization Alpha; at site "Plant 1" there are 2 open permits, 1 running regulated clock, 1 pending signature and 1 open hold
- **When** an administrator with `configuration.administer` switches the pack off for the organization on 2027-05-04 with reason "pilot ended"
- **Then** the answer is `409 pack_switch_blocked` with counts 2, 1, 1, 1, the message "Cannot switch off Safety: 2 open permits, 1 open regulated clock, 1 pending signature, 1 open hold. Close or reassign them first.", each item with kind, record id and site, and the `app.pack_switch` rows are unchanged

### PEN-52-AC2: Switch succeeds when everything is closed, and records stay

- **Given** the 5 items of AC1 are closed or reassigned
- **When** the same switch is repeated
- **Then** it succeeds, `pack_switch.changed` is written with the reason, the records created under the pack remain readable and exportable, and an empty-block preview returns `items: []`

### PEN-52-AC3: Site scope and organization scope

- **Given** open items exist only at "Plant 1" and "Plant 2" has a site override `on`
- **When** the pack is switched off for the site "Plant 2" with a reason, and then for the whole organization
- **Then** the first succeeds; the second lists only items whose effective state comes from the organization row, so the items at "Plant 2" are ignored and the items at "Plant 1" block; switching on is never blocked

### PEN-52-AC4: Tenant isolation and oracle-free listing

- **Given** organization Bravo has an open permit and organization Alpha has none; the Alpha administrator has grants for "Plant 1" only while 2 open holds sit at "Plant 3"
- **When** the Alpha administrator tries to switch off, and the Bravo permit id is requested through the preview
- **Then** Bravo's items never appear; the "Plant 3" holds appear only as a count ("2 more at sites you cannot see"), not as ids or labels; a request naming Bravo's pack row id answers 404 `not_found` (negative control: the Bravo administrator sees the Bravo permit)

### PEN-52-AC5: Audit row survives the refusal

- **Given** the blocked attempt of AC1
- **When** the 409 is returned
- **Then** `config.pack_switch.blocked` exists (written and committed before the response) with the counts and reason, no `pack_switch.changed` row exists for that attempt, and on the successful retry `pack_switch.changed` is written in the same transaction as the new `pack_switch` row

### PEN-52-AC6: Signed records are untouched by a switch

- **Given** a pack record signed on 2027-03-01 with a stored hash `3ab9...` and signature state `signed`
- **When** the pack is switched off and on again and the signing rule for the record type is toggled
- **Then** the signature row, its hash, state and signed content are byte for byte the same, and the structural test finds no write to the signature tables in the switch path

### PEN-52-AC7: A switch and a new open item cannot interleave

- **Given** a switch-off transaction holding the pack row lock and a second connection creating a permit under the same pack
- **When** both run at the same time
- **Then** either the switch is blocked by the new permit, or the permit creation waits for the switch and is then refused because the pack is off (`409 pack_not_active`); the result is never a pack that is off with an open permit created after the check

## Deferred

None. Items of a kind whose source table is not yet merged cannot exist; the blocker for that kind returns an empty list until its table exists (holds and pending signatures come from R3 and R5).

## Resolution (Run 9 R7)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aadc4fa (QA, before the code; WIP dc7ccad2); code d9474f6a, 8905482b (M110 and the R7 backend, R6 create routes require an operation id), aef55744 and 09370625 (screens), c783caa8 (D1 signing time, D2 retained records stay readable), 647ef36a and 66e1c9cb (K740: the database clock on every signing path), 56ddef49, 6915e549, 5af52d5b (QA test fixes and the K741 amendments authorized by the Orchestrator), b83fe43e (release notes Module K section), 0d02d59b and ba750b17 (QA E2E spec fixes).
- Suites: unit R7 9 red -> 9/9, full unit 2220/2220; structural Run9RoundR7 59/73 red -> 73/73 (+ slices 143, 76, 153; release notes 6/6); integration R7 91/93 red -> every R7 class green (Run9.R7 93/93 with isolation); regression Export 263/263, Pack|Run9.R2 183/183, Permit|Hold|Run9.R5 330/330, Run9.R6 59/59, Visibility|Run9.R4 146/146, Audit 442/442, Isolation 1568/1568; signing classes after K740/K741: R2RetentionAnchor 13/13, R3SignatureContent 16/16, R3StepUp 14/14, R3GroupAck 7/7, R3SlotView 4/4, R3Amendment 5/5, R3Certification 7/7, Run3 Signature|Closeout|Seal 115/115; frontend R7 7 red -> 7/7, full 2028/2028; ng build initial 599.00 kB of 600 kB; E2E run9-r7 first pass 1/3 (spec route and selector defects, one screen fix), then 3/3 three times; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r6 + assets-r4 + locations-r4 23/24 then the run9-r6 timing race fixed in the spec (a0379d59) and run9-r6 3/3 three times; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Platform, export protection, release evidence, clock health and pack switch-off are RS for Owner (Gate 5: K717-K742). Deferred UI recorded in finding R9-F22. The orchestrator closes after merge.
