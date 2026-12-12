---
id: SAF-48
title: "Confined-space permit lifecycle"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-48 (Must, Pack-1); CG G1; G3 grounding SAF-48"
tag: PARTIAL
decisions: ["Addendum S17 (a), (b), (c), (f), (h), (k), (l)", "Addendum S23", "Addendum S27", "Addendum S22", "SFD7", "PD4", "D4a", "WOM-27"]
owner-overlap: "SAF-47, SAF-01, SAF-51 (children), SAF-53 (board), SAF-68 (R6), WOM-27 (start gate), LabelService"
screens: ["Permit prepare (scr-prm-new)", "Permit detail with cancel dialog (scr-prm-detail)", "Permit print page (scr-prm-print)"]
components: []
---

# SAF-48 - Confined-space permit lifecycle

## Requirement

Full source text: "**Confined-space permit lifecycle.** (a) The permit is prepared before entry is authorized. (b) The entry supervisor named on the permit signs before entry begins; entry cannot be started in the app without a signed, current permit (online: fails closed, PD4). (c) The completed permit is available at the point of entry: printable page with QR on the asset or space, and a live view for the attendant. (d) The planner enters the time needed for the job; the permit's end cannot be set later than that time (the system cannot judge whether the time is right; it records who set it). (e) The entry supervisor **cancels** the permit when the work is done or when a condition not allowed by the permit arises; cancellation records time and reason. (f) A canceled permit is retained for **at least 1 year** (per source 1910.146(e)(6); SAF-68). (g) Any problems met during the entry are noted on the permit at cancellation. Extension point: core permit engine (CORE GAP G1), WOM-27."

## Grounding

Tag: PARTIAL. REUSE: status pending until required slots signed, fail-closed start gate, cancel with reason and audit, optional signed cancel. NET-NEW: planner duration with setter, cancel authority by role, problems at cancel, print page with QR, permit instance screens, per-template retention anchored at cancel, cancel of an expired permit.

- Pending until signed: `PermitRules.Start` (`PermitRules.cs:~175-188`); only current counts (`PermitRules.CountsAt` `:~200`).
- Gate input only when the order carries a required permit item: `WorkOrderSafetyPanel.cs:150-157`; fail closed `StartGateContracts.cs:42`.
- `expires_at = activation + version.max_duration_minutes`, no planner input: `PermitService.cs:268-270`; `CreateSubjectPermit` (`PermitR5Contracts.cs:82`) has no duration.
- Cancel authority is execute or edit at the site, not the signer role: `CancelAsync` `PermitService.cs:287-318`, `EnsureRightsAsync :~412`; `CancelPermit` carries only Reason (`PermitR5Contracts.cs:99`).
- No QR or print for permits: labels print assets and locations only (`LabelEndpoints.cs:29,41`); no permit route in `app.routes.ts` (R9-F19).
- Retention anchor and per-template period not wired (SAF-01).

SAF findings: (i) entry cannot be "started in the app" separately: the app has work-order start only, and an entry log does not exist (SAF-54); (ii) the engine fixes the end from the template; (iii) who may cancel when the supervisor is off shift (F1 open question 11) had no enforcement point; it gets one here (rule f). Also: expiry flips the status so a permit past its end cannot show as still open (SAF-53).

## Design

Rulings: S17 (a), (b), (c), (f), (g), (h), (l); S23 (confined-space cancelled floor 12 months anchored at the permit close, event `cancelled`); S27. RS: permits are regulated records; retention.

- (a) Prepare: `POST /permits` creates status `pending` with draft fields (SAF-47). (b) Slot 1, role `entry_supervisor`, must be signed by the named supervisor; the work-order start gate and `GET /permits/status` count only `current`.
- (d) Duration: `POST /permits` body `requestedDurationMinutes` (required when the version has `duration_required`); new columns on `work_order_permit`: `requested_duration_minutes`, `duration_set_by`, `duration_set_at` with CHECK `requested_duration_minutes <= version max_duration_minutes`. At activation `expires_at = issued_at + requested_duration_minutes`; no route extends it after activation (409 `permit_duration_fixed`); before activation a change by a user with execute or edit at the site records the new setter. Audit `workorders.permit.duration_set`.
- (e) Cancel authority: `POST /permits/{id}/cancel` allowed when the caller holds the template's `cancel_signer_role` at the site (basis `role`) or holds `permits.administer` at the site with `overrideReason` of 10 to 500 characters (basis `administer`); else 403 `permit_cancel_not_authorized` ("Only the entry supervisor or a permit administrator can cancel this permit"). Stored in new columns `cancel_authority_basis`, `cancel_override_reason`; the second path writes `workorders.permit.cancel_authority_override`. Execute or edit alone no longer suffices. `permits.administer` is a verb of a new area `permits` (S22, spec section 5).
- (g) Problems: the cancel body carries `entries` for `post_sign` fields (starter field `problems_noted`); they are written as `permit_field_entry` rows before the status update in the same transaction (the terminal trigger refuses later writes). A required post_sign field empty at cancel refuses 422 `permit_field_required_at_cancel`.
- Cancel of an expired permit: a permit past its end is `expired` and stays on the board as "past end, not cancelled" until cancelled; the terminal trigger `tg_work_order_permit_terminal` is re-created to allow exactly one transition `expired` to `cancelled` (disclosed core change; reading of S17 (f) and (k)).
- (f) Retention: stamper event `cancelled`, 12 months from the version (`retention_months` 12, floor 12).
- (c) Print and live view: `GET /permits/{id}/print` returns the print model (template name and version, all fields and entries, signatures with name and time, authorized end in site time zone, QR image of the permit's live-view link); `GET /labels/permits/{id}` renders the label. The QR carries only the link `/permits/{id}`; a user without site rights gets 404. Audit `workorders.permit.printed`. Screens `scr-prm-print`, `scr-prm-detail` (live view for the attendant, refresh by the existing poll).
- Events and tables: spec sections 3, 7. Cancellation of a permit that has an open child: SAF-51.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: "who cancels" is the question an auditor asks first; the record must say role or administrator override and why.
- Rosalie Thibodeaux [SME]: when the supervisor went home, the lead needs a real way to cancel, with a reason, not a workaround that backdates things.

## Acceptance

### SAF-48-AC1: prepare, sign, current, with the planner's time

- **Given** `cse_entry` v1 (max 480 minutes) and planner Luis Ortiz at Plant 1 (America/Chicago)
- **When** Luis creates permit "P-0021" on 2027-03-02 with `requestedDurationMinutes` 240, and Dana Reyes (entry supervisor, named) signs slot 1 at 08:10
- **Then** the permit is `current`, `issued_at` 08:10, `expires_at` 12:10, `duration_set_by` Luis; a request of 600 minutes is 422 `permit_duration_exceeds_template` and no row is created

### SAF-48-AC2: cancel authority (negative and override)

- **Given** P-0021 current and user Pat Neal with `work_orders.execute` at Plant 1 and no role or administer right
- **When** Pat cancels; then Mei Okafor, with `permits.administer` at Plant 1, cancels with reason "Work done, supervisor off shift" and no override reason, then with overrideReason "Dana Reyes off shift since 17:00, lead confirmed space is clear"
- **Then** Pat gets 403 `permit_cancel_not_authorized`; Mei's first call is 422 `override_reason_required`; the second cancels, `cancel_authority_basis` `administer`, and `workorders.permit.cancel_authority_override` is written

### SAF-48-AC3: problems noted at cancellation, retention

- **Given** P-0021 with slot 1 signed and the template field `problems_noted`
- **When** Dana cancels on 2027-03-02 at 11:40 with reason "Work complete" and entry `problems_noted` "Atmosphere alarm at 09:20, entrants exited, retested clear"
- **Then** status `cancelled`, `cancelled_at` 11:40, one `permit_field_entry` for `problems_noted`, audit `workorders.permit.cancelled`, and the retain-until stamp is 2028-03-02

### SAF-48-AC4: expired then cancelled

- **Given** P-0022 current until 2027-03-03 12:00 and not cancelled
- **When** the expiry job runs at 12:01 and Dana cancels at 13:30 with reason "Forgot to close"
- **Then** the permit shows status `expired` and "past end, not cancelled" on the board between 12:01 and 13:30, then `cancelled` with `cancelled_at` 13:30; a second cancel is 409 `permit_already_closed`

### SAF-48-AC5: print page and QR

- **Given** P-0021 cancelled
- **When** Dana opens `/permits/{id}/print` and a Bravo user scans the same QR link
- **Then** Dana sees every field, entry and signature with times in America/Chicago and the QR target `/permits/{id}`; the Bravo user gets 404 same body as an unknown id; NC1 an Alpha user at Plant 1 opens the link (200), NC2 an Alpha user prints (201 audit row `workorders.permit.printed`)

### SAF-48-AC6: audit same transaction

- **Given** the audit writer fails during cancel
- **When** Dana cancels P-0021
- **Then** status stays `current`, no `permit_field_entry` row exists, and no retention stamp exists

### SAF-48-AC7: concurrent cancel

- **Given** two requests to cancel P-0021 sent in the same second with different operation ids
- **When** both are processed
- **Then** exactly one succeeds; the other gets 409 `permit_already_closed`; one `workorders.permit.cancelled` row exists

## Deferred

The entry log and live attendant count (SAF-54) is deferred (S29). F1 open question 11 (who may cancel off shift) is recorded for counsel (S30); the built default is the role plus the administer path.

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: practitioner reading of the starter confined-space fields and counsel question on cancel when the supervisor is off shift (S30). The orchestrator closes after merge.
