---
id: SAF-51
title: "Linked permits"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-51 (Should, Pack-1); CG G1; G3 grounding SAF-51"
tag: PARTIAL
decisions: ["Addendum S17 (g)", "Addendum S27", "Addendum S16 (lockout record, R5)", "SFD7", "PEN-34"]
owner-overlap: "SAF-47 (item 15), SAF-48 (cancel), SAF-50, SAF-37 to 44 (lockout record, R5)"
screens: ["Permit detail cancel dialog (scr-prm-detail)"]
components: []
---

# SAF-51 - Linked permits

## Requirement

Full source text: "**Linked permits.** A permit can list other permits it depends on (for example a hot work permit inside a confined-space entry) and a lockout record. Canceling a parent permit shows the open child permits and asks the supervisor to cancel or keep each; nothing is canceled silently."

## Grounding

Tag: PARTIAL. REUSE: `app.permit_link` (ended not deleted, one open link per pair), `LinkAsync` and `EndLinkAsync`, gate counting of linked permits. NET-NEW: the cancel-parent prompt with a per-child decision, a direction for "depends on", the lockout target (R5).

- `permit_link` `M099:145-187`; `uq_permit_link_open` `:173`; write-once trigger `tg_b_permit_link_write_once`; `PermitService.LinkAsync` and `EndLinkAsync` (`:322-382`); audit `workorders.permit.linked` and `.link_ended`.
- `CancelAsync` (`PermitService.cs:287-318`) never reads `permit_link`.
- `ck_permit_link_target` allows work_order or permit only (`M099:162`); no lockout record exists in core.
- `link_kind` is free text `^[a-z][a-z0-9_]{0,39}$`, default `covers`; no direction field.

SAF findings: (i) F1 says cancelling the parent shows open children and asks cancel or keep each; the built link is a counting aid for the gate with no cancel coupling. (ii) F1 cites a lockout record the core does not have; it is a pack record from R5 (S16).

## Design

Rulings: S17 (g); S16 for the lockout target; S27. RS: permits are regulated records.

- Convention: a link with `link_kind` `depends_on` from permit P to permit C means P (parent) depends on C (child). The prepare screen offers "Add a permit this one depends on" which creates that link; the SAF-47 item 15 field text stays beside it.
- `GET /permits/{id}/cancel-preview` (`.Requires(Areas.WorkOrders, Actions.View)`) lists open `depends_on` children (permit number, template, status, expires, subject) and, once R5 lands, the linked lockout record (information only, not cancellable here).
- `POST /permits/{id}/cancel` with open children and no decision for every one returns 409 `permit_children_open` with the list; a decision per child is `{childPermitId, action: cancel|keep, reason?}`; unknown child 422 `child_decision_invalid`. `cancel` runs the full cancel of the child in the same transaction under the child's own rules (authority, minimum wait, required at-cancel fields); if any child cannot be cancelled the whole request fails 409 naming the child and nothing changes. `keep` leaves the child open, the link stays open, audit `workorders.permit.child_kept`; the board shows "parent cancelled, child open" (SAF-53). Nothing is cancelled that the caller did not name.
- Authority: the caller needs cancel authority on each child (SAF-48 rule), else 403 `permit_cancel_not_authorized` naming the child.
- Cycles: a link making a permit its own ancestor is refused 422 `permit_link_cycle`.
- Audit: existing `workorders.permit.cancelled` per child and parent, `workorders.permit.link_ended` when a cancelled child's link ends, new `workorders.permit.child_kept`; no new table.
- Lockout target: `permit_link.target_kind` gains `lockout` with the R5 migration (CHECK widening), not in R2.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: a hot work permit left open inside a closed confined-space permit is the finding; the prompt must name each open child before the parent closes.
- Rosalie Thibodeaux [SME]: when a child cannot close yet (fire watch wait), say which one and why, and do not half-close the parent.

## Acceptance

### SAF-51-AC1: open children are listed, decisions required

- **Given** confined-space permit "P-0040" with open child hot work permits "P-0041" and "P-0042", entry supervisor Dana Reyes, Plant 1
- **When** Dana cancels P-0040 on 2027-05-11 without decisions
- **Then** 409 `permit_children_open` listing P-0041 and P-0042 with status and expiry; P-0040 is still `current`

### SAF-51-AC2: per-child cancel or keep, nothing silent

- **Given** the same permits and Dana holds cancel authority on both children
- **When** she cancels P-0040 with decisions P-0041 cancel (reason "Weld complete") and P-0042 keep
- **Then** P-0040 and P-0041 are `cancelled`, P-0042 is `current`, its link stays open, and audit has `workorders.permit.cancelled` twice and `workorders.permit.child_kept` once

### SAF-51-AC3: a child that cannot cancel stops everything (negative)

- **Given** P-0041 has a minimum fire watch wait until 11:30 and the request arrives at 11:10 with P-0041 marked cancel
- **When** Dana submits
- **Then** 409 `permit_minimum_wait_not_reached` naming P-0041; P-0040 and P-0041 are unchanged and no audit row exists

### SAF-51-AC4: tenant and site isolation with negative control

- **Given** the permits of Alpha, a Bravo user and an Alpha user outside Plant 1
- **When** each calls `GET /permits/{id}/cancel-preview` for P-0040
- **Then** 404 same body as an unknown id, no child listed; NC1 Dana reads it (200), NC2 Dana adds a link to a Plant 1 permit (201); a link to a Bravo permit id is 404

### SAF-51-AC5: audit in the same transaction

- **Given** the audit writer fails on the second child
- **When** Dana submits decisions for both children
- **Then** no permit changed state and no audit rows were written

### SAF-51-AC6: concurrency

- **Given** two supervisors cancel P-0040 and P-0041 in the same second
- **When** both requests run
- **Then** the first wins; the second is 409 `permit_already_closed`; exactly one `workorders.permit.cancelled` per permit exists

## Deferred

The lockout record as a link target depends on the R5 pack record `lockout_record` (S16); the target kind is added then. Owner: Developer, R5.

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
