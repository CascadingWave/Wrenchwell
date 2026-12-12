---
id: CO-R7-3
title: "F114 closeout settings (including verifier_may_be_creator) take effect only after a second administrator approves (carry-over)"
module: "Work orders (closeout settings); Rules (workorders.closeout rule set); Audit"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "Runs/Run3 Gate 5 report s1.1 E5 (F114); Run 4 Gate 5 report s2.3 ('carry'); Runs/Run2/Overseer_Rulings_For_Scott.md Run 3 ruling 11 ('require a second administrator approval in a later run'); Runs/Run7/work/carryover_candidates.md A1 (F114); code Work/CloseoutSettingsService.cs:45-97, :94-96; Rules/RulesService.cs:58-117; Config/ConfigChangeLog.cs:120-125; Retention/RetentionService.cs:195-205; Api/Endpoints/WorkOrderEndpoints.cs:75-79; Work.Contracts/CloseoutContracts.cs:275, :368-369; frontend features/work-orders/wo-closeout-settings.ts"
parent: "Run 3 ruling 11 / F114, carried through Run 4, 5 and 6 without being built. Round R1 (Mediums, tenant-scope-adjacent)."
decisions: ["Run 3 ruling 11", "Addendum D84 and D87 (rule data is regulated content; fixed separation of duties)", "RS (roles, audit)"]
owner-overlap: "WOM-03/WOM-28/WOM-29/WOM-31 (closeout settings tab), PLT-17 (delegation), rule-set approval (RulesService), retention policy approval"
screens: ["scr-wom-type-list (Closeout settings tab)"]
components: ["CloseoutSettingsService.SaveAsync", "CloseoutSettingsService.ApproveAsync (new)", "CloseoutSettingsService.GetAsync (pending draft in the view)", "IApprovalPolicy.EnsureSeparateApprover", "CloseoutEvents.SettingsDrafted (new)", "workorders.closeout rule set (status draft)", "wo-closeout-settings.ts"]
---

# CO-R7-3 - Closeout settings need a second administrator

## Requirement

Re-read on main aa4bbb2 (2026-11-11). The defect stands and no later report lists it as built.

### F114 - one administrator changes regulated behaviour alone (OPEN, Medium by ruling)

- `PUT /work-orders/settings/closeout` (`WorkOrderEndpoints.cs:78`, `Requires(WorkOrders, Administer).OnAllSites()`) calls `CloseoutSettingsService.SaveAsync` (`CloseoutSettingsService.cs:45-97`). It validates, supersedes the organization's previous approved version (`:77-83`), and inserts the new rule set DIRECTLY as `Status = Approved` with `ApprovedBy = actor.ActorId` and `ApprovedAt = clock.UtcNow` (`:85-89`), then writes `workorders.closeout.settings_updated` (`:104-109`). The author is the approver: nobody else sees or accepts the change. The values include `verifier_may_be_creator` (whether the person who created an order may verify it), `reopen_window_days`, `failure_fields_max` and `low_risk_excluded_rank_max`.
- The platform already has the two-person pattern for rule data: `RulesService.DraftOverrideAsync` creates a `Status = "draft"` org version (`RulesService.cs:79`), and `ApproveAsync` (`:97-117`) calls `approvals.EnsureSeparateApprover(set.CreatedBy, actor.ActorId, ...)` (D84: rule data is regulated content, so its separation is fixed, not a setting; `ConfigChangeLog.cs:120-125`), supersedes the previous approved version, and writes `rule_set.approved`. Retention policy approval does the same (`RetentionService.cs:203`). The closeout service is the one rule-data writer that bypasses it.
- Fix: draft plus approver, local to `CloseoutSettingsService`:
  1. `SaveAsync` keeps its request shape and all validation (`:50-71`), but writes the new version as `Status = "draft"` (no `ApprovedBy`, no `ApprovedAt`, the previous approved version is NOT superseded and `EffectiveTo` is NOT touched), `CreatedBy` = the drafter (audit column), and returns the view with `pendingDraft` set (id, version, the proposed values, drafter name, drafted at). One open draft per organization: a second `PUT` while a draft is open replaces nothing and answers 409 `closeout_settings_draft_open` with the existing draft (the drafter may withdraw it, below).
  2. New `ApproveAsync(Guid draftId)` (`POST /work-orders/settings/closeout/{draftId}/approve`, same `Requires(WorkOrders, Administer).OnAllSites()`): loads the draft of rule set `workorders.closeout` of this organization, `approvals.EnsureSeparateApprover(draft.CreatedBy, actor.ActorId, "You drafted these settings; another administrator must approve them.")` (403; also refuses approving on the drafter's behalf through a delegation, as the platform helper does), then the supersede loop and approval stamp exactly as `SaveAsync` does today (`:77-89`, moved, not rewritten), `effective_from` as drafted (a start date before approval day is allowed only if still >= today at approval: re-validated, 422 if the date has passed, then the drafter re-drafts), audit `workorders.closeout.settings_updated` with old and new values (existing event, now written at approval, i.e. when the change takes effect).
  3. New `RejectAsync` / withdraw (`POST .../{draftId}/reject` with a reason; the drafter may withdraw, another administrator may reject): the draft becomes `withdrawn`. FINDING: `rules.rule_set.status` is `CHECK (status IN ('draft','approved','superseded'))` (`M006_RetentionRulesConfiguration.generated.sql:232`) and `ww_app` holds only SELECT, INSERT, UPDATE on it (`:444`, no DELETE), so a draft can be neither withdrawn nor removed today. New migration **M077** (hand-written SQL, for example `M075_RuleSetWithdrawn.sql`; last on disk is `M074_Run6Gate4Hardening.sql`): drop and re-add the status CHECK (constraint name read from the catalog) with `'withdrawn'` added, and extend `rules.tg_rule_set_freeze` so a `withdrawn` row is immutable like approved and superseded (the freeze at `M006_RetentionRulesConfiguration.controls.sql:28-43` guards only those two). Audited `workorders.closeout.settings_rejected`. The generic `RulesService` is unaffected.
  4. `GetAsync` (`:30-43`) stays "what is in force" and adds the pending draft to the view; lookups (`rules.IntAsync`, `rules.BoolAsync`) read only approved versions, so a draft changes nothing until approved. Verify: `RuleLookup` ignores `draft` rows (the generic `RulesService` drafts rely on this).
- The generic Rules draft route (`RulesService.DraftOverrideAsync`) already accepts a draft of `workorders.closeout` (it is not a platform-only set, `RuleLookup.cs:160-163`). A draft created through the generic route and approved through the generic `ApproveAsync` is two-person already; make `CloseoutSettingsService` and `RulesService` agree: the closeout approve route approves ANY open draft of `workorders.closeout`, and the generic route continues to work (sibling path, tested).
- Baseline backfill: NONE needed in data. Existing approved organization versions (written by one administrator under the old behaviour) are immutable (`tg_rule_set_freeze`, M006 controls) and stay the baseline; the rule applies to every change from this run on. The audit already records who approved each (`settings_updated` with old/new). A one-time audit note is not written. (Item-list wording "baseline backfill" is read as "existing versions stay as the baseline"; see Open questions.)
- Conservative ruling (RS, recorded in `rulings_A_part1.md`): an organization with ONE administrator can no longer change closeout settings at all until a second holder of `work_orders.administer` exists; it keeps the platform defaults or its current approved version. No break-glass path. Reason: a break-glass exception is the hole the finding closes. Reversible by a later ruling.

**REUSE (confirmed paths):** `RulesService` draft/approve semantics, `IApprovalPolicy.EnsureSeparateApprover`, `RuleSet`/`RuleValue` entities and the supersede loop already in `CloseoutSettingsService.cs:77-89`, `CloseoutEvents.SettingsUpdated`, `ConcurrencyException(before)` handling, the settings tab `wo-closeout-settings.ts`. **NET-NEW:** the draft write path, `ApproveAsync`, `RejectAsync`, the pending-draft part of the view, two endpoints, events `workorders.closeout.settings_drafted` and `workorders.closeout.settings_rejected` (constants in `CloseoutEvents` AND `docs/audit/event-catalog.md`, same change; the registry test enforces), the tab's draft banner and Approve/Reject buttons. One migration, M077 (the status CHECK widening above, data-free), no new permission (reuses `work_orders.administer`), no new table.

**Blast radius.** Closeout settings only: reopen window, who may verify, failure fields, low-risk rank. Anything that reads `workorders.closeout` through `RuleLookup` sees the same values until approval. The Run 3 `CloseoutApiGapTests` that save settings and read them straight back must approve with a second administrator first (named test amendment). `PUT` response changes from "settings in force" to "settings in force plus pending draft". Closed orders never change (each stores its mode); unchanged. Risk Medium.

**Permissions.** No new verb. Drafting and approving both need `work_orders.administer` at all sites (`OnAllSites`); approval additionally needs a person other than the drafter (fixed rule, not the organization's creator-cannot-approve setting).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: "the creator may verify their own order" is the setting an auditor asks about; changing it alone is the failure mode two-person control exists for [INF].
- Priya Nair [SME]: one rule-data writer that skips the approver is a platform inconsistency; fixed separation matches D84 [INF].
- Marcus Delacroix [SME]: a single-administrator site can be locked out of a legitimate change; the cost of the conservative ruling is real and should be said in the screen text [INF, U].

## Acceptance

### CO-R7-3-AC1: F114 red test, one administrator cannot make a closeout change take effect
- **Given** administrator A and a current setting `verifier_may_be_creator = false`
- **When** A saves `verifier_may_be_creator = true`
- **Then** the answer is 200 with a pending draft, `GET` of the settings still reports `false`, the approved version is not superseded, the rule lookup (`rules.BoolAsync(workorders.closeout, verifier_may_be_creator)`) still returns `false`, a creator still cannot verify their own order, and a `workorders.closeout.settings_drafted` row exists; the test fails on main aa4bbb2 because the value is `true` immediately

### CO-R7-3-AC2: the drafter cannot approve, a second administrator can
- **Given** the draft of AC1
- **When** A tries to approve it, then administrator B approves it
- **Then** A gets 403 (and also when acting on the drafter's behalf through a delegation), B succeeds, the settings now read `true` from the draft's `effective_from`, the previous version is `superseded` with `EffectiveTo` set, `ApprovedBy` is B, and exactly one `workorders.closeout.settings_updated` row carries old and new values and B as actor

### CO-R7-3-AC3: only one open draft, reject and withdraw
- **Given** an open draft
- **When** a second `PUT` arrives, then the drafter withdraws, then another administrator rejects a new draft with a reason
- **Then** the second `PUT` answers 409 `closeout_settings_draft_open` carrying the existing draft, withdrawal and rejection leave the in-force values unchanged, each writes `workorders.closeout.settings_rejected`, and a new draft can then be saved

### CO-R7-3-AC4: validation and the date rule are kept
- **Given** the existing validation tests (reopen 1 to 365, failure fields 1 to 6, rank >= 1, no past start date)
- **When** a draft is saved with a bad value, and when a draft's `effective_from` has passed by the time it is approved
- **Then** the bad draft is 422 and nothing is stored; the stale-date approval is 422 and the draft stays open for re-drafting

### CO-R7-3-AC5: sibling paths, the generic rule-set route and concurrency
- **Given** a draft of `workorders.closeout` made through the generic `RulesService` route and one made through the closeout `PUT`
- **When** each is approved by a second administrator, and a stale `RowVersion` is sent
- **Then** both approve to the same in-force result, a stale `RowVersion` gives the existing 409 concurrency answer with the current view, and `GetAsync` for a user without `work_orders.administer` is still 403

### CO-R7-3-AC6: tenant isolation and audit
- **Given** organizations A and B with drafts
- **When** an administrator of B lists or approves A's draft id
- **Then** 404 (RLS plus the explicit org check), B's own settings are untouched, the audit registry structural test passes with the two new constants listed in `docs/audit/event-catalog.md`, and the audit rows carry ids and values, never person text

### CO-R7-3-AC7: single-administrator organization (ruling)
- **Given** an organization with one holder of `work_orders.administer`
- **When** that person drafts
- **Then** the draft is stored and the screen states that a second administrator must approve; nothing takes effect; approval by the same person is refused (AC2)

## Out of scope here

Other rule-set writers (`SettingsService.UpdateApprovalsAsync` for `platform.approval_defaults` is a separate, deliberately organization-level setting per `RuleLookup.cs:160-163`); a break-glass or delegated-approval path; notifications to the second administrator (a pending item on their Home is workstream B/Home, not built here; the draft shows on the settings tab and in the existing audit list).

## Open questions

- Scott: confirm that a one-administrator organization is stuck until it has a second administrator (the conservative ruling), or give a break-glass rule.
- Migration number: CO-R7-15 owns M077 and M076, so this entry takes M077 (stage 3 sequencing); the orchestrator confirms the final number (M001-M074 frozen; last on disk `M074_Run6Gate4Hardening.sql`). If withdraw were cut, a draft could only end by approval and a re-draft would be impossible: do not cut it.
- "Baseline backfill" in the item list: read as "existing approved versions remain the baseline and are not re-approved"; if a stamp of historical single-approver versions is wanted, say so (default: none, they are immutable).
- Spec-accuracy notes: the candidate list cites "CloseoutSettingsService.cs lines 96-98" for the missing two-person path; the approval stamp is at `:85-89` and the audit at `:104-109` on main (the file has 110 lines). The candidate says "Not fully verified"; verified here by reading the whole file: there is no draft state, no second-approver check and no pending-draft view.

## Test notes

integration (T-I): new Run7 `CloseoutSettingsApprovalTests` (AC1 to AC7); amend Run3 `CloseoutApiGapTests` (settings saves) to approve with a second administrator (named amendment, not a loosened assertion). structural (T-S): audit registry test (new constants and catalog rows); a structural check that `CloseoutSettingsService` contains no `Status = Approved` assignment outside `ApproveAsync`. frontend (vitest): the draft banner and the Approve and Reject buttons; `tab keys` unchanged.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa (backend) and f789913 (screen). Run7 CloseoutSettingsApprovalTests AC1-AC7 and M075RuleSetWithdrawnTests green; vitest wo-closeout-settings-r7 9/9 (red first 7/9); Playwright run7-r1 desktop 3/3 and 320 px phone 1/1 (red first).
- Disposition: resolved, verified by targeted integration, unit and E2E runs on the developer stack (Gate 4 full regression owed)
