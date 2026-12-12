---
id: SAF-52
title: "Permit offline behavior (1b)"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-52 (Should, Pack-2, with 1b); CG G1; G3 grounding SAF-52"
tag: PARTIAL
decisions: ["Addendum S17 (m)", "Addendum S28", "Addendum S26", "Addendum S23", "PD4", "WOM-27", "MOB-10", "PEN-53", "D25"]
owner-overlap: "SAF-01 (template data), SAF-48, SAF-53 (supervisor alert), Run 8 MOB-05 and MOB-10, PEN-53 (rule naming)"
screens: []
components: ["Mobile work-order status screen permit gate"]
---

# SAF-52 - Permit offline behavior (1b)

## Requirement

Full source text: "**Permit offline behavior (1b).** Each template states, as data, whether it may be used from the device's cached permit list when offline, and the **staleness limit** (PD4). A legally required template defaults to **no offline start** unless the administrator sets a limit with a recorded reason. Anything started on cache is flagged at sync; a permit that expired or was canceled meanwhile is reported to the supervisor. Extension point: WOM-27, MOB-10."

## Grounding

Tag: PARTIAL. REUSE: the server status contract (`GET /permits/status` with `AsOf`, `VerifiedUntil`, `StalenessMinutes`), the Run 8 cache and sync, the closeout flag `permit_expired_offline`, back-dated judgement `CountsAt`. NET-NEW: per-template data, device checks of staleness and hard-stop mode, flag on start, report to supervisor, subject and linked permits in the flag.

- `PermitStatusView` (`PermitR5Contracts.cs:120-123`); rule `permit_status_staleness_minutes` default 60 (`system-seed.json:720-721`; `PermitService.cs:32,121-122`), org-wide; hold analogue `offline.status_staleness_minutes` (`AssetR7Contracts.cs:11`).
- Feed sends only `SyncPermit(string? Number, DateTimeOffset ValidTo)` plus `PermitRequired` (`Mobile.Contracts/MobileSyncContracts.cs:46-47,112`; `MobileFeedAssembler.cs:143-157`); pending permit omitted.
- Device gate `permitStartGate(permit, nowMs, cachedAtMs)` (`mobile/src/domain/permits.ts:5-17`) checks only `validTo > now`; it never compares `cachedAt` to a limit, reads hard-stop mode or calls `/permits/status`.
- "Flagged at sync" exists only for closeout: `CloseoutService.FlagPermitExpiredOfflineAsync` (`CloseoutService.cs:195-206`) sees `p.WorkOrderId == w.Id` only.
- A start on a permit cancelled meanwhile is accepted silently (`PermitRules.CountsAt` `:~200-208`).

SAF findings: (i) F1 says a legally required template defaults to no offline start; the device allows an offline start for any permit with an unexpired cached `validTo`. (ii) F1 says anything started on cache is flagged; only closeouts are. (iii) the PEN-53 note that nothing on the device reads the status contract is correct: nothing does.

## Design

Rulings: S17 (m); S28 (mobile changes limited to the permit gate and the procedure view; the `/mobile` unit suite runs when touched); S26 (notification type from the manifest); D25 (closing is never blocked on the device). RS: permits are regulated records.

- Template data (SAF-01 columns, version level): `offline_start_allowed boolean` default false, `offline_staleness_minutes int` (1 to 1440), `offline_reason text`. CHECK: allowed needs a staleness limit; allowed on a `hard_stop` version needs `offline_reason` of 10 to 500 characters (the recorded reason). Person-only protected attribute, audit `checklists.permittemplate.offline_changed`. The org-wide rule stays as the fallback for permits whose version has no limit and as the server default shown in `GET /permits/status`; rule naming is unified with PEN-53 by the Developer (one name in code, documented).
- Server contract: `SyncPermit` gains `hardStop bool`, `offlineAllowed bool`, `stalenessMinutes int?`, `asOf` (feed time), additive; `MobileFeedAssembler` fills them from the permit's version; `GET /permits/status` items add the same fields. OpenAPI changelog "additive".
- Device gate (`/mobile`): `mobile/src/domain/permits.ts` `permitStartGate(permit, nowMs, cachedAtMs, online)` returns allowed only when the permit is current, `validTo > now` and, when offline, `offlineAllowed` is true and `now - cachedAt <= stalenessMinutes`. A hard-stop permit with `offlineAllowed` false: "This permit needs a connection to start (hard stop). Cached as of <time>". Stale: "Permit list is older than the <n> minute limit: connect to check (as of <time>)". An internal (warn and reason) permit offline: start allowed with a warning and a typed reason sent as `offlineReason`; never a block. Closing stays ungated (`closeoutGate`). Files touched: `mobile/src/domain/permits.ts`, `mobile/src/domain/__tests__/permits.test.ts`, `mobile/src/app/wo/[id]/status.tsx` (passes the new fields and shows the message), `mobile/src/store/types.ts` (Permit type), `mobile/src/api/schema.d.ts` (regenerated), `mobile/src/testing/r3Contract.ts` (contract comment P1), `mobile/src/sync/__tests__/pull-a3.test.ts` (feed fixture). No new screen. Revision and sync time are shown in the message (S28).
- Server on apply of a start with `OccurredAt` from the device: resolve the order's permits through the same closure as the safety panel (`WorkOrderSafetyPanel.cs:100-118`: own, subject and linked), then (1) write `workorders.permit.started_on_cache` (always, with cache time and permit id), notify the site supervisors through `WorkOrderNotices`, manifest type `permit_offline_start`; (2) if the permit expired or was cancelled between the cache time and the apply, write `workorders.permit.offline_start_flagged` and send the supervisor notice type `permit_offline_start_invalid` (S26). The start itself is still judged at the occurred time (`CountsAt`), nothing is discarded. The closeout flag is extended to subject and linked permits.
- Audit: events above; no table.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: in a basement with no signal the tech must be told why the start is blocked and what to do; never a silent failure, and finished work still closes.
- Walter Fontaine [SME]: a legally required permit started on a list that is hours old is the scenario he would not defend; the default is no offline start and any exception carries a written reason.

## Acceptance

### SAF-52-AC1: legally required default, no offline start

- **Given** `cse_entry` v1 (hard stop, `offline_start_allowed` false) and a technician's device last synced 2027-06-08 07:00 America/Chicago holding permit "P-0050" valid to 15:00
- **When** the device is offline at 09:00 and the technician starts the work order
- **Then** the gate blocks with "This permit needs a connection to start (hard stop)", no start is queued, and a closeout queued later is not blocked

### SAF-52-AC2: limit with a recorded reason, then staleness

- **Given** version 2 sets `offline_start_allowed` true, `offline_staleness_minutes` 120, `offline_reason` "Plant basement has no signal, supervisor on site"; a version without the reason
- **When** the administrator saves the version without the reason, and later the device (synced 07:00) starts at 08:30, then at 09:30
- **Then** the first save is 422 `offline_reason_required`; the start at 08:30 is allowed; at 09:30 it is blocked with the limit message and the as-of time

### SAF-52-AC3: started on cache is flagged at sync, expired or cancelled meanwhile reported

- **Given** the allowed start at 08:30 was queued; P-0050 was cancelled online by the supervisor at 08:45
- **When** the device syncs at 09:15
- **Then** the start is applied at its occurred time, audit has `workorders.permit.started_on_cache` and `workorders.permit.offline_start_flagged`, supervisor Mei Okafor receives `permit_offline_start_invalid` naming the permit and times; nothing is discarded

### SAF-52-AC4: subject permit is flagged too

- **Given** a permit on the asset only (no work order of its own) reached through the closure
- **When** a start applies from cache
- **Then** the same events are written (the earlier closeout-only flag would have missed it)

### SAF-52-AC5: tenant isolation with negative control

- **Given** the feed for Alpha's technician and a Bravo technician
- **When** each syncs
- **Then** each feed contains only own-organization permits with the new fields; Bravo's device asking for P-0050 gets 404; NC1 the Alpha device reads P-0050 (200), NC2 applies a start (201)

### SAF-52-AC6: audit in the same transaction

- **Given** the audit writer fails when the start is applied
- **When** the device syncs
- **Then** the queue keeps the item for retry (conflict state), no start and no flag exist

### SAF-52-AC7: idempotent replay

- **Given** the same queued start replayed twice with the same operation id
- **When** the server applies both
- **Then** one `started_on_cache` row and one supervisor notice exist

## Deferred

Real-device checks of the gate (no signal in a basement) remain an owed human check (S29). The `/mobile` unit suite is run because the gate files change (S28).

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: offline gate and started-on-cache flow on a real device (S28, F548). The orchestrator closes after merge.

- Disposition marker: live-auth-owed - the offline start gate on a real device and the server's started-on-cache flagging after a real sync are proven by unit and integration tests only (owed human check on a device, S28).
