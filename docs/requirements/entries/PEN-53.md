---
id: PEN-53
title: "Offline status cache for holds and impairments (server contract)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R7"
status: Resolved
source: "Module K PEN-53 (Should, Later); CG-44; F4 FG12; FLT-60; HCF-29; decision PD4; grounding K6 section PEN-53"
tag: NET-NEW
decisions: ["Addendum D26", "Addendum D17", "Addendum D14", "Addendum D28", "PD4"]
owner-overlap: "PEN-37 holds (R5, data source), PEN-22 offline first signing (Run 8 client half), MOB-09 and MOB-10 (Run 8), PEN-09, WOM-47"
screens: []
components: []
---

# PEN-53 - Offline status cache for holds and impairments (server contract)

## Requirement

Full source text: "**Offline status cache for holds and impairments.** The hold status (PEN-37) is cached on the device with a staleness limit, as permit status is (PD4). A cache older than the limit shows \"status unverified\"". Priority Should (Later). Source rows CG-44; F4 FG12; FLT-60; HCF-29.

This run delivers only the server contract (D26). The device cache and the "status unverified" display belong to Run 8.

## Grounding

Tag: NET-NEW (server half), and the client half waits for Run 8. REUSE: asset and location read models, the idempotent client operation layer, site scoping. NET-NEW: a hold status read contract with `as_of`, a staleness limit rule value.

- `ClientOperations.cs:10` idempotent writes ("offline-ready design P8/DR1"); `app.signature.client_time` and `device_id` (M038); `work_order_permit.client_time/device_id`; `location_node.offline_wanted` (`Entities.g.cs:1781`).
- PD4 lives only in the decision register (`cmms-decision-register.md:113`: cached permit status with a staleness limit set by the administrator; anything unverified is flagged at sync); no code constant or rule key exists. Not found by `staleness`, `stale_after`, `offline`, `service worker`, `cached permit` in backend and frontend source.
- Hold status (PEN-37) is built in R5 (new `app.hold`); it does not exist on main today.

SAF findings for this row:
- SAF-53a: K says "as permit status is (PD4)": PD4 is an accepted decision, not a built behavior; nothing in this tree caches permit status. The offline permit cache is a Run 8 item; this contract is the hold analogue and can serve the permit status later.
- SAF-53b: K lists `FLT-60` for the hold cache; FLT-60 (F4 line 141) is a core 1b mobile behavior, so PEN-53 is mobile-only on the client side and belongs to Run 8 scope.

## Design

- No new table (the data is PEN-37's `app.hold`). One rule value: rule set `mobile.offline`, key `offline.status_staleness_minutes` (default 60 [INF], allowed 5 to 1440), admin-overridable by the existing rule value service.
- Read contract: `GET /api/v1/hold-status?site_id=&changed_since=` (permission `assets.view`, site scoped by the caller's grants) returns `{as_of, staleness_limit_minutes, subjects: [{subject_kind (asset, location), subject_id, status (held, none), holds: [{hold_id, hold_kind, since, impairment}]}]}`. `as_of` is the database clock at the start of the read (UTC). With `changed_since` it returns only subjects whose hold state changed after that instant, including a subject whose last hold was released (status `none`) so a device can clear its cache. A single-subject form `GET /api/v1/assets/{id}/hold-status` and `/locations/{id}/hold-status` returns the same object for one subject. The existing asset and location detail read models gain additive fields `hold_status` and `hold_status_as_of`.
- The client compares `as_of` with its own staleness limit and shows "status unverified"; the server never decides staleness for a device (Run 8 client half).
- Visibility (D14): a subject the caller cannot see, or in another site or organization, answers the same 404 and never appears in the list; counts never include it.
- Audit: reads are not audited; changing the staleness value writes the existing rule-value change audit row. No new event, no new retention type, no table to register.
- Permission: existing `assets.view`; changing the limit needs `configuration.administer`.
- RS: isolation (site scoping and oracle-free 404) and export (nothing new to export).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Terrence Boudreaux (AI lens) [SME]: a driver in a yard with no signal needs to know "held as of 14:05", and a status that is a day old must not look like a green light [INF].
- Priya Nair (AI lens) [SME]: `as_of` has to be the server clock, not the device clock; otherwise a wrong device clock hides staleness [INF].

## Acceptance

### PEN-53-AC1: Server returns hold status with as_of and the limit

- **Given** site "Depot North" has asset "Truck 12" with an open hold placed 2027-04-02T13:10:00Z and asset "Truck 14" with none, and the staleness limit is 60 minutes
- **When** a user with `assets.view` at that site calls `GET /hold-status?site_id=...` at 2027-04-02T15:30:00Z
- **Then** the body has `as_of` 2027-04-02T15:30:00Z (database clock), `staleness_limit_minutes` 60, "Truck 12" with status `held` and the hold since 13:10:00Z, and "Truck 14" with status `none`

### PEN-53-AC2: Delta read clears released holds

- **Given** the hold on "Truck 12" is released at 2027-04-02T16:00:00Z
- **When** a device calls with `changed_since=2027-04-02T15:30:00Z`
- **Then** only "Truck 12" is returned, with status `none` and a new `as_of`; "Truck 14" is not returned

### PEN-53-AC3: Limit validated (negative)

- **Given** an administrator with `configuration.administer`
- **When** they set `offline.status_staleness_minutes` to 2, and then to 5000
- **Then** both answer `422 staleness_limit_invalid`, the value is unchanged, and a user without `configuration.administer` gets 403

### PEN-53-AC4: Tenant isolation and out-of-site

- **Given** organization Bravo has a held asset; organization Alpha's user is granted site "Depot North" only and a held asset exists at "Depot South"
- **When** the Alpha user requests Bravo's asset id, and the "Depot South" asset id, and lists the hold status for "Depot South"
- **Then** the single-subject requests answer the same 404 `not_found` as for a random id, the list for "Depot South" answers 404, and no list ever includes those subjects; negative control: a Bravo user gets 200 for Bravo's asset and a "Depot South" user gets 200 for the "Depot South" asset

### PEN-53-AC5: Hidden record answers like a missing one

- **Given** a visibility rule (D14) that hides a hold type from the Operator role
- **When** an Operator calls the contract for the asset carrying such a hold
- **Then** the asset shows status `none` for the hidden hold type, the response is identical in shape to an asset without a hold, and no count or filter reveals the hidden hold

### PEN-53-AC6: Setting change is audited in the same transaction

- **Given** the limit is 60
- **When** an administrator sets it to 30
- **Then** the existing rule-value change audit row (old 60, new 30, actor) is written in the same transaction as the new value, and the next read returns `staleness_limit_minutes` 30

## Deferred

The device-side cache, the "status unverified" display when the cache is older than the limit, and the flag of anything unverified at sync (PD4) are Run 8 work (MOB-09, MOB-10, PEN-22 client half). Reason: Run 8 runs in parallel and owns the native client and the device store (D26). They are built here only if Run 8 has merged into main before Round 7, in which case the branch is rebased and they are built; otherwise a written register entry (K500 and up) records the deferral. Run 8 can derive "held at time T" from the hold table's start and release instants.

## Resolution (Run 9 R7)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aadc4fa (QA, before the code; WIP dc7ccad2); code d9474f6a, 8905482b (M110 and the R7 backend, R6 create routes require an operation id), aef55744 and 09370625 (screens), c783caa8 (D1 signing time, D2 retained records stay readable), 647ef36a and 66e1c9cb (K740: the database clock on every signing path), 56ddef49, 6915e549, 5af52d5b (QA test fixes and the K741 amendments authorized by the Orchestrator), b83fe43e (release notes Module K section), 0d02d59b and ba750b17 (QA E2E spec fixes).
- Suites: unit R7 9 red -> 9/9, full unit 2220/2220; structural Run9RoundR7 59/73 red -> 73/73 (+ slices 143, 76, 153; release notes 6/6); integration R7 91/93 red -> every R7 class green (Run9.R7 93/93 with isolation); regression Export 263/263, Pack|Run9.R2 183/183, Permit|Hold|Run9.R5 330/330, Run9.R6 59/59, Visibility|Run9.R4 146/146, Audit 442/442, Isolation 1568/1568; signing classes after K740/K741: R2RetentionAnchor 13/13, R3SignatureContent 16/16, R3StepUp 14/14, R3GroupAck 7/7, R3SlotView 4/4, R3Amendment 5/5, R3Certification 7/7, Run3 Signature|Closeout|Seal 115/115; frontend R7 7 red -> 7/7, full 2028/2028; ng build initial 599.00 kB of 600 kB; E2E run9-r7 first pass 1/3 (spec route and selector defects, one screen fix), then 3/3 three times; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r6 + assets-r4 + locations-r4 23/24 then the run9-r6 timing race fixed in the spec (a0379d59) and run9-r6 3/3 three times; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Platform, export protection, release evidence, clock health and pack switch-off are RS for Scott (Gate 5: K717-K742). Deferred UI recorded in finding R9-F22. The orchestrator closes after merge.
- This entry: server half only; the device half is deferred to Run 8 (D26).
