---
id: CO-R7-8
title: "A11 (Tier-1): activeTo, targets and season are not protected on an active regulated PM (carry-over)"
module: "Scheduling (PM schedules, change control, PM import)"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "Run 4 Gate 5 report (A11, 'do next', Tier-1 candidate); Run 4 G4 self-review CR-4/CR-12, delta review CR-16 ('CSE A11 stays listed'); Runs/Run7/work/carryover_candidates.md A2 (Run 4 Lows); code Scheduling/PmScheduleSupport.cs:30-45 (ProtectedNames, DraftCosmeticNames), :415-453 (Flat, AllChanges, ProtectedChanges); Scheduling/PmScheduleService.cs:131-166 (UpdateAsync), :154-156 (the comment); Scheduling/PmScheduleImport.cs:451-466; Scheduling.Contracts/PmContracts.cs:274-288; tests Run4/PmChangeControlTests.cs, PmLifecycleTests.cs, PmScheduleApiTests.cs"
parent: "Run 4 Low A11, carried through Runs 5 and 6 and marked 'do next'. Round R1 (Mediums and Tier-1 candidates)."
decisions: ["Planning spec 4.3 (protected attributes of a regulated PM)", "PM2 and PM4 (change control)", "RS (roles, audit; regulated change control)", "Addendum D24"]
owner-overlap: "PMS-xx (PM schedules), CP1-CP4 (change proposals), PM import (PmScheduleImport), K79/K89 protected attributes added in Run 5/6"
screens: ["PM schedule edit", "PM change proposal", "PM schedule CSV import"]
components: ["PmScheduleSupport.ProtectedNames", "PmScheduleSupport.Flat", "PmScheduleService.UpdateAsync", "PmScheduleImport planning", "PmChangeProposal"]
---

# CO-R7-8 - A11: protect activeTo, targets and season on an active regulated PM

## Requirement

Re-read on main aa4bbb2 (2026-11-11). The defect stands; the code itself records it as open: `PmScheduleService.cs:154-155` "...though only ProtectedNames need a proposal once active (CSE A11 stays listed)".

### A11 - three attributes change on an active regulated PM without a proposal (OPEN, Tier-1 candidate)

- Rule (spec 4.3, `PmScheduleSupport.cs:30`): the protected attributes of a regulated PM change only through an approved proposal once it is not a draft. `PmScheduleService.UpdateAsync` (`:131-166`) computes `changedProtected = ProtectedChanges(p, before, input)` (`:142`) and answers 409 `pm_proposal_required` (`:143-147`) when `p.Regulated && p.State != PS.Draft` and any protected name changed. `ProtectedChanges` is `AllChanges(...).Where(k => ProtectedNames.Contains(k))` (`PmScheduleSupport.cs:452-453`).
- `ProtectedNames` (`:32-38`) lists: regulated, hardMaxValue, hardMaxUnit, earliestAllowedValue, earliestAllowedUnit, sourceCitation, intervalEffectiveDate, procedureRevision, earlyCompletionRule, triggers, regulatory, authority, requirementText, certificateRequired, hardMaxAction. It does NOT list `activeTo`, `targets` or `seasonMonths`, although `Flat` (`:420-436`) does key them: `["activeTo"] = i.ActiveTo?.ToString("O")` (`:428`), `["targets"] = string.Join(";", ...)` (`:433`), `["seasonMonths"] = ...` (`:425-426`). So on an active regulated PM an editor with `scheduling.edit` can: end the schedule early (`activeTo`), drop or add assets, classes or locations (`targets`), or exclude months (`seasonMonths`), each of which changes which regulated work is generated, with no second person and no proposal (the edit is audited as `PmEdited` with old and new snapshot, `:163`, but nobody approves it).
- Fix: add `"activeTo"`, `"targets"` and `"seasonMonths"` to `ProtectedNames` (`PmScheduleSupport.cs:32-38`), with a one-line comment per name (A11). That one list drives all three enforcement points: `UpdateAsync` (409 `pm_proposal_required`, attributes named in the answer), `ProposeAsync` (the proposal already carries the full proposed definition, `PmChangeProposal.ProposedSnapshot`, and records `ChangedAttributes`), and the CSV import planner (`PmScheduleImport.cs:453` uses the same `ProtectedNames`: a changed row becomes a PROPOSAL op `OpProposal`, not an update). Approval of a proposal applies the full snapshot (A10 behaviour), so the approved version carries the new `activeTo`, targets and season; confirm in the test that the approve path writes them (it must, since `Flat` is built from the same input).
- Update the comment at `PmScheduleService.cs:154-155` (no longer "stays listed").
- Draft behaviour unchanged: on a Draft all changes except `DraftCosmeticNames` already count for activation separation (`:156-157`); a Draft may change these three freely.
- Behaviour change to state in the change note: on an ACTIVE or SUSPENDED regulated PM, adding or removing an asset target, ending the schedule, or changing the season now requires a proposal and a second approver; non-regulated PMs and Drafts are unaffected. PM CSV import rows that change these on a regulated active PM become proposals (the import summary already reports proposal ops).
- Ruling (RS, conservative, reversible): protect exactly these three, not `activeFrom` (a future start date of an already-active schedule: see Open questions). Recorded in `rulings_A_part1.md`.

**REUSE (confirmed paths):** `ProtectedNames`, `Flat`, `AllChanges`, `ProtectedChanges`, the 409 `SchedulingCodes.ProposalRequired` path, `PmChangeProposal`, the import proposal op. **NET-NEW:** three entries in one array, one comment update; tests. No migration, no permission, no new table, no new event (existing `PmEdited`, `PmVersionProposed`, decision events carry the attributes).

**Blast radius.** Every edit of an active or suspended regulated PM (UI form, API, CSV import, API keys with `scheduling.edit`), including edits that touch only these fields; targets are rewritten by `WriteTargetsAsync` on every `UpdateAsync` (`:160`), but only a CHANGE of the comparison string trips the rule (an edit that leaves targets as they were does not). `RebaseInstancesAsync` is unaffected. Seeded demo regulated PMs: the demo and E2E flows that edit targets of an active regulated PM must use a proposal (check `run4-r*` and demo specs). Risk Medium (Tier-1, deliberate friction).

**Permissions.** No new verb. Existing: edit needs `scheduling.edit` at every target site; a protected change needs a proposal (`scheduling.edit`) and an approver with `scheduling.approve` who is not the proposer (existing PM4/PM5 rules).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: ending a regulated PM, dropping an asset from it, or skipping its season are exactly the changes an inspector asks "who approved that" about [INF].
- Marcus Delacroix [SME]: a seasonal regulated task (a pre-winter check) skipped by one editor is an easy way to miss a due date; the season is a protected interval property [SME, INF].
- Priya Nair [SME]: one list drives UI, API and import, so one fix covers all three and a field added later is covered only if someone remembers to list it; the draft side is already fail-closed (CR-16), the active side is still allow-listed [INF].

## Acceptance

### CO-R7-8-AC1: A11 red test, each of the three needs a proposal on an active regulated PM
- **Given** an ACTIVE regulated PM with two asset targets and no season restriction
- **When** an editor with `scheduling.edit` PUTs a body that (case a) sets `activeTo`, (case b) removes one target, (case c) sets `seasonMonths` to six months
- **Then** each answers 409 `pm_proposal_required` naming the attribute (`activeTo`, `targets`, `seasonMonths`), the PM is unchanged (row version, targets, instances), no `PmEdited` row is written, and each case fails on main aa4bbb2 (the edit succeeds)

### CO-R7-8-AC2: the proposal path carries and applies them
- **Given** the same three changes sent as proposals and a second person with `scheduling.approve`
- **When** the proposals are approved
- **Then** the new version has the `activeTo`, targets and season, `ChangedAttributes` names them, future cycles are rebased (a removed target's future instances end, an `activeTo` stops generation after the date, the season excludes the months), the proposer cannot approve their own (existing 403 `separation_of_duties`), and past cycles are untouched

### CO-R7-8-AC3: sibling paths unchanged
- **Given** a Draft regulated PM, an active NON-regulated PM, and an active regulated PM edited only in unprotected attributes (name, description, lead time)
- **When** each is edited, including `activeTo`, targets and season on the first two
- **Then** all three edits succeed with the existing audit rows (no proposal needed); an active regulated PM edited with identical targets and `activeTo` (a no-op re-save) succeeds

### CO-R7-8-AC4: CSV import follows the same list
- **Given** a PM CSV that changes the targets of an active regulated PM and one that changes only the name
- **When** the import is planned and committed
- **Then** the first row is a proposal op (summary says so; PM unchanged until approved), the second is an update

### CO-R7-8-AC5: tenant isolation and audit
- **Given** organizations A and B each with an active regulated PM
- **When** B's editor sends A's PM id
- **Then** 404; the audit rows for A's proposal carry ids and attribute names, never personal text

## Out of scope here

`activeFrom` (see Open questions); A10 (proposal approval re-applies the full snapshot), A13, A14, A15 (other Run 4 Lows, CO-R7-16); the PM form's wording for the new refusal (the existing 409 handler on the form already names attributes; check the message reads well for `targets`, a frontend text nit, not a new feature).

## Open questions

- Scott: `activeFrom` of an already-active regulated PM is also unprotected (it is in `Flat`, not in `ProtectedNames`). It was not named in A11 and is not changed here. Default: leave; confirm.
- Scott: is friction on regulated target changes acceptable for the demo organization's seeded regulated PMs (their targets can no longer be edited directly once active)?
- Spec-accuracy notes: the candidate list cites `PmScheduleService.cs:155` ("CSE A11 stays listed"): the comment is at `:154-155` on main; the protected list is `PmScheduleSupport.cs:32-38`, not in the service file. The candidate names the attributes "activeTo, targets, season"; the `Flat` key for season is `seasonMonths`. The candidate says the PM import path was changed in Run 4 (CR-9 item) and not verified here; `PmScheduleImport.cs:453` uses `ProtectedNames`, so it is covered by the same fix.

## Test notes

integration (T-I): Run4 `PmChangeControlTests` / `PmScheduleApiTests` (extend: AC1 red per attribute, AC3 siblings), PM import tests (AC4), a proposal approval test (AC2); isolation (AC5) in the PM isolation theory. structural (T-S): optional check that every `Flat` key is either in `ProtectedNames`, in `DraftCosmeticNames`, or in a short explicit list of "unprotected by decision" names (`name`, `description`, `estimatedHours`, `leadTimeDays`, `kind`, ..., `activeFrom`) so a future field cannot silently be left out: a new test, listed so the next run does not repeat A11. Run the whole Run 4 PM suite as the regression net.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 PmProtectedAttributesTests AC1 and AC4 red first then green; Run4 PmChangeControlTests, PmScheduleApiTests green.
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
