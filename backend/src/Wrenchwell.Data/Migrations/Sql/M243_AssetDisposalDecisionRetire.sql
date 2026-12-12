-- M243 (Run 14 round R5, retire guards and their decisions; Functional Spec Refrigerant R5 sections 2.2 (M260), 3.8, 4 and 5; REF-58;
-- Addendum RR22, RC16). The spec's proposed number M260 (RefrigerantR5RetireDecisionKinds) is taken as M243 (RC16: the next free number
-- after M242). Relaxing or additive only: M001-M130 and M200-M242 are not edited; M212 stays frozen (disclosed amendment of its table).
-- No new table, no data change (every existing row is a disposal decision and gets for_action 'dispose' through the constant default,
-- which every new CHECK and the widened unique key hold).
-- app.asset_disposal_decision (M212; append-only: ww_app SELECT and INSERT only, tg_reject_update, tg_reject_delete, tg_reject_truncate):
-- 1. blocker_kind (M212 unnamed CHECK asset_disposal_decision_blocker_kind_check) gains pm_cycle: a decision about an open regulated PM
--    cycle of the asset (guard open_regulated_pm_cycle, REF-58). The M212 list is restated in full.
-- 2. decision (M212 unnamed CHECK asset_disposal_decision_decision_check) gains kept_open: the customer keeps a regulated clock (or PM
--    cycle) running across a reversible retire. The M212 list is restated in full.
-- 3. for_action text NOT NULL DEFAULT 'dispose' CHECK in (retire, dispose) (ck_asset_disposal_decision_for_action): the action the
--    decision was recorded for (the route's forAction, spec 5). A disclosed fork beyond spec 2.2 (which stores forAction only in the audit
--    payload), taken for RS clock integrity: without it a kept_open decision recorded for a retire would read as a decided blocker when
--    the same asset is later disposed, so a disposal could pass an open regulated clock. The guards read decisions of THEIR action only.
--    Every existing row was recorded by DisposeAsync (Run 13), so the default states the truth for them and keeps old callers unchanged.
-- 4. ck_asset_disposal_decision_kept_open: kept_open only for a retire and only about a clock or a PM cycle (a disposal ends the asset,
--    so nothing is kept open by it; an out-of-service episode or order is never kept open by this table).
-- 5. uq_asset_disposal_decision_blocker (M212: org_id, blocker_kind, blocker_id) is re-created under the SAME name over
--    (org_id, for_action, blocker_kind, blocker_id): one decision per blocker AND action, so a kept_open retire decision does not stop the
--    later disposal decision about the same clock. Relaxing only (every row set the old key accepted, the new key accepts); a concurrent
--    second decision for the same action still answers 23505 on the same name (409, the service code is unchanged). Decisions survive a
--    reactivation (spec 3.8, "decisions kept"): a second retire of the same asset finds the earlier retire decision of a blocker decided.
-- The row stays immutable (tg_reject_update refuses every update; ADD COLUMN fires no trigger). tg_immutable_keys (M212) is not
-- recreated: it is unreachable while tg_reject_update refuses every update.
-- Locks: ADD COLUMN with a constant default (catalog only, no rewrite); each CHECK is a DROP then ADD NOT VALID then VALIDATE (a short
-- ACCESS EXCLUSIVE lock, then a scan without rewrite); the unique key is re-built over a small append-only table (ACCESS EXCLUSIVE for
-- the build). All in one migration transaction, so no moment without the unique key is visible.

-- ---------------------------------------------------------------- 1. blocker kinds
ALTER TABLE app.asset_disposal_decision DROP CONSTRAINT asset_disposal_decision_blocker_kind_check;
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT asset_disposal_decision_blocker_kind_check CHECK (
  blocker_kind IN ('clock','out_of_service','out_of_service_order','pm_cycle')) NOT VALID;
ALTER TABLE app.asset_disposal_decision VALIDATE CONSTRAINT asset_disposal_decision_blocker_kind_check;

-- ---------------------------------------------------------------- 2. decisions
ALTER TABLE app.asset_disposal_decision DROP CONSTRAINT asset_disposal_decision_decision_check;
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT asset_disposal_decision_decision_check CHECK (
  decision IN ('closed_with_reason','ended_by_owner_change','kept_open')) NOT VALID;
ALTER TABLE app.asset_disposal_decision VALIDATE CONSTRAINT asset_disposal_decision_decision_check;

-- ---------------------------------------------------------------- 3. the action a decision is for
ALTER TABLE app.asset_disposal_decision ADD COLUMN for_action text DEFAULT 'dispose' NOT NULL;
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT ck_asset_disposal_decision_for_action CHECK (
  for_action IN ('retire','dispose')) NOT VALID;
ALTER TABLE app.asset_disposal_decision VALIDATE CONSTRAINT ck_asset_disposal_decision_for_action;

-- ---------------------------------------------------------------- 4. kept_open only on a retire, about a clock or a PM cycle
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT ck_asset_disposal_decision_kept_open CHECK (
  decision <> 'kept_open' OR (for_action = 'retire' AND blocker_kind IN ('clock','pm_cycle'))) NOT VALID;
ALTER TABLE app.asset_disposal_decision VALIDATE CONSTRAINT ck_asset_disposal_decision_kept_open;

-- ---------------------------------------------------------------- 5. one decision per blocker and action
ALTER TABLE app.asset_disposal_decision DROP CONSTRAINT uq_asset_disposal_decision_blocker;
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT uq_asset_disposal_decision_blocker UNIQUE (org_id, for_action, blocker_kind, blocker_id);
