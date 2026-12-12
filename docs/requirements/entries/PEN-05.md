---
id: PEN-05
title: "Version in force on the start-event date"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-05; Module K PEN-05; CG-03; F5 CG3; REF-35"
tag: PARTIAL
decisions: ["D5", "D2", "D4", "D28", "D29", "PK1"]
owner-overlap: "PMS-21 deadline clock (version by start date, in-flight keeps version), PEN-01 template versions, PEN-06 calculation parameter sets (as-of date), PR03 6.11 migration of in-flight clocks, Clocks spec CT3"
screens: ["clock card on the work order (existing, version history and migration)", "scr-clk-version-change-list (new, existing list pattern)"]
components: []
---

# PEN-05 - Version in force on the start-event date

## Requirement

Full source text: "**Version in force on the start-event date.** A clock picks the pack content version that was in force **on the start-event date**, not the date the clock was created (a late entry keeps the earlier version). A running clock keeps its version; moving it to a newer version is an approved, logged action (PMS-21, PR03 6.11). **Acceptance:** an event dated before a rule change, entered after it, uses the old rule"

Open question carried from the source: Counsel: may a shortened rule apply to open clocks? (F5 disagreement 4). RS, answered conservatively by D5 below.

## Grounding

- Tag: PARTIAL. REUSE (built): `ClockTemplateService.VersionForStartAsync` (:159-166) picks the version whose effective window holds the START local date and is called with the start date, not the creation date (`DeadlineClocks.cs:72`); the clock stores `ClockTemplateVersionId` (:78); a running clock keeps its version (`DeadlineClocks.cs:110,247`; PMS-21 AC5); a new version cannot start in the past (`ClockTemplateService.cs:205-207`). NET-NEW: the approved, logged migration of a running clock (CT3) and the as-of date for calculation parameters.
- `RuleLookup.GetAsync(setName, key, asOf)` and `rules.rule_set.effective_from/to` exist (`Data/RuleLookup.cs:17,25`; M006:223-236) but the clock engine never passes the start date to them.
- CT3 appears only in text (M046 header 77-79; Clocks spec 6.1); no route, no service method, no test; the template snapshot hard-codes `migration = false` (Grounding K1 PEN-05).
- Approved-by-other-person pattern: `work_order_clock_extension` and `ck_work_order_clock_extension_not_requester` (M046:84-92).
- SAF-K1-11: "pack content version" in the K text is, as built, the clock template version, not `rules.rule_set` or `platform.pack_content`. Resolution: the entry covers both: the template version by start date (built, regression-tested here) and the calculation parameter set by the run's as-of date (PEN-06).
- SAF-K1-12: a new version cannot be back-dated, so the old-rule case arises from a late-entered event dated before the new version's effective date, not from a retroactive shortening. Resolution: back-dating stays refused; the acceptance below uses a version published with a future effective date.
- SAF-K1-13: CT3 has no route, method or test. Resolution: built here (`app.work_order_clock_version_change`, three endpoints, three events).

## Design

D5 (conservative, RS, counsel question open): a running clock keeps the version it started under. Moving it to a newer version is a new approved, logged action. A shortened rule (a newer version giving an earlier due date) never applies to an open clock without that approval.

Data (additive, new migration for the version-change table):
- `app.work_order_clock_version_change` (org_id, id, clock_id, from_version_id, to_version_id, proposed_by, proposed_at, reason, due_before, due_after (date or instant), shortens boolean, state `proposed|approved|rejected|withdrawn`, decided_by, decided_at, decision_note). Composite PK, UUIDv7, FORCE RLS, no DELETE grant, a state-guard trigger (WW001), a CHECK `decided_by <> proposed_by` (the separation of duties is the row's own constraint, as in `ck_work_order_clock_extension_not_requester`). One open (`proposed`) change per clock (partial unique index).
- No change to `work_order_clock` columns beyond what PEN-02 adds; on approval `clock_template_version_id` and `clock_template_version` are updated and the due recomputed from the original start local date with the new version's parameters (same `ComputeDue`).

Service: `DeadlineClocks.ProposeVersionChangeAsync`, `ApproveVersionChangeAsync` (uses `IApprovalPolicy.EnsureSeparateApprover`), `RejectVersionChangeAsync`. The proposal stores the before and after due so the approver sees them; `shortens` is true when the new due is earlier; a shortening approval needs `accept_shortening: true` and a decision note (conservative: no default approval). Approval writes the existing `workorders.clock.retargeted` with `action: version_migrated` plus the entity events below. `ClockTemplateService` snapshot payload now sets `migration` from the real action.

Calculation parameters: every calculation run takes its parameter set by the as-of date of the event (local date of `occurred_at`), see PEN-06; a clock started from a calculation event keeps the run, and so the parameter set, that it started under.

API (permission area.verb): `POST /clocks/instances/{clockId}/version-changes` (`clocks.administer`); `POST /clocks/version-changes/{id}/approve` and `/reject` (`clocks.administer`, other person); `GET /clocks/version-changes?state=` (`clocks.view`).

Audit and retention: `clocks.versionchange.proposed`, `clocks.versionchange.approved`, `clocks.versionchange.rejected`, plus `workorders.clock.retargeted` on approval; record type `work_order_clock_version_change` (follows `work_order_clock`, regulated true, purge false). RS: roles (separation of duties), audit, retention.

Protected attributes: the version of an open regulated clock; AI never proposes, approves or applies a version change (D30).

Thin screen: `scr-clk-version-change-list` on the existing list pattern (columns clock, from, to, due before, due after, shortens, state; actions approve, reject).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Colette Landry [SME]: the repair window that applied the day the leak was found is the one a service manager expects; a later rule change must not quietly move an open job in either direction.
- Walter Fontaine [SME]: whether a shortened rule may apply to open clocks is a counsel question; the conservative default is that it does not, without a named approver and a note.

## Acceptance

### PEN-05-AC1: Event dated before the rule change, entered after it, uses the old rule (source acceptance)

- **Given** template `test_pack.repair` version 1 (30 days, effective 2027-01-01) and version 2 (45 days, saved 2027-03-10, effective 2027-03-15), a work order created 2027-03-01 at a Chicago site
- **When** on 2027-03-20 a user starts a clock with `StartAt` 2027-03-12
- **Then** the clock uses version 1 and is due 2027-04-11, its explanation names "version 1, in force on the start date 2027-03-12", and the clock record shows created 2027-03-20 and started 2027-03-12

### PEN-05-AC2: Event on or after the effective date uses the new rule

- **Given** the same templates
- **When** a clock is started with `StartAt` 2027-03-15
- **Then** it uses version 2 and is due 2027-04-29 (45 days)

### PEN-05-AC3: Running clock keeps its version until an approved migration

- **Given** the version 1 clock of AC1, running
- **When** a user with `clocks.administer` proposes a migration to version 2 with reason "Pack rule update", and a different administrator approves it
- **Then** the clock moves to version 2 with due 2027-04-26 (2027-03-12 plus 45 days), `workorders.clock.retargeted` with `action: version_migrated` and `clocks.versionchange.approved` are written, the version history shows both versions, and the proposal row states due before 2027-04-11 and due after 2027-04-26

### PEN-05-AC4: Shortening and self-approval are refused (negative)

- **Given** a clock on version 2 (45 days, due 2027-04-26) and a proposal to migrate to a version 3 of 20 days (due 2027-04-01, shortens true)
- **When** the proposer tries to approve it, and then another administrator approves without `accept_shortening`
- **Then** the first is refused 403 ("You proposed this change; another administrator must approve it"), the second is refused 422 "This change shortens the deadline; confirm with accept_shortening and a note", and the clock stays on version 2

### PEN-05-AC5: Back-dated versions stay refused (negative)

- **Given** the template editor on 2027-03-20
- **When** an administrator publishes a version with effective date 2027-03-01
- **Then** it is refused 422 "A new version cannot start in the past; running clocks keep their version" and nothing is stored

### PEN-05-AC6: Calculation parameter set follows the event date

- **Given** parameter set P1 (limit "20.00") effective 2027-01-01 to 2027-03-14 and P2 (limit "15.00") effective 2027-03-15 for calculation `ratio_annualized` v1
- **When** a run is stored on 2027-03-20 with occurred-at date 2027-03-12
- **Then** the run records P1 and as-of 2027-03-12; a run occurring 2027-03-15 records P2

### PEN-05-AC7: Tenant and site isolation with a negative control

- **Given** a pending version change of organization A
- **When** a user of organization B and an out-of-site user of A open or approve it, and A's own approver opens it (negative control)
- **Then** both strangers get 404 `not_found` and the list shows no row; the owner sees it

### PEN-05-AC8: Audit and concurrency

- **Given** two administrators approve the same proposal at the same moment
- **When** both commit
- **Then** exactly one `clocks.versionchange.approved` row exists in the same transaction as the version update, the loser gets 409 `clk_invalid_transition`, and with a failing audit insert the clock keeps its version

## Deferred

Applying the migration to pack content other than clock templates and calculation parameter sets (for example a pack rule set read by another module) is the owner module's row; R1 delivers the as-of rule for these two. The counsel question stays open and is listed in the Rulings for Owner.

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
