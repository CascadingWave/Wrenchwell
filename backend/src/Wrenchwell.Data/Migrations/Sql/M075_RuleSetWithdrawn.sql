-- M075 (Run 7 round R1a, CO-R7-3 / F114: closeout settings take effect only after a second administrator approves; Fix item 3).
-- Additive only: M001-M074 are not edited (M006 is read, never changed). Data-free: nothing is deleted and no row is rewritten.
-- A draft rule set that is rejected or withdrawn becomes status 'withdrawn' (ww_app holds SELECT, INSERT, UPDATE on
-- rules.rule_set and no DELETE, so a draft is never removed); a withdrawn version is final.
-- 1. rules.rule_set.status (rule_set_status_check, implicit column CHECK of M006, name read from pg_constraint) gains
--    'withdrawn'. Dropped and re-added under its own name with every earlier value kept (the M066 pattern), NOT VALID and
--    then validated.
-- 2. ck_rule_set_approved_complete (M006) keeps its rule for 'approved' and 'superseded' organization versions; a 'withdrawn'
--    row, like a 'draft', carries no approval. New ck_rule_set_withdrawn_unapproved: a withdrawn version never carries an
--    approval stamp (it was never approved, so a stamped-then-withdrawn row cannot exist).
-- 3. rules.tg_rule_set_freeze is replaced with CREATE OR REPLACE: the M006 body unchanged for 'approved' and 'superseded'
--    (immutable except approved -> superseded and effective_to), plus: a 'withdrawn' row refuses every UPDATE (WW001, the
--    same code as the approved freeze). draft -> withdrawn stays allowed (the function never restricted draft rows); approved
--    or superseded -> withdrawn stays refused by the existing rule. Same signature, LANGUAGE plpgsql, SECURITY INVOKER and no
--    search_path setting, as M006 defined it (the M074 trigger-function replacement idiom); the trigger itself is unchanged.
-- Not here, by design: no grant change (ww_app keeps SELECT, INSERT, UPDATE; no DELETE); no new index (RuleLookup reads only
-- 'approved' and 'superseded', so withdrawn rows never answer a lookup; ix_rule_set_asof stays WHERE status = 'approved').
-- Locks: DROP / ADD CONSTRAINT takes a brief ACCESS EXCLUSIVE lock on rules.rule_set; each VALIDATE scans the table once under
-- SHARE UPDATE EXCLUSIVE (a small table: one row per rule set version); CREATE OR REPLACE FUNCTION takes no table lock.

-- ---------------------------------------------------------------- 1. status gains withdrawn
ALTER TABLE rules.rule_set DROP CONSTRAINT rule_set_status_check;
ALTER TABLE rules.rule_set ADD CONSTRAINT rule_set_status_check CHECK (
  status IN ('draft','approved','superseded','withdrawn')) NOT VALID;
ALTER TABLE rules.rule_set VALIDATE CONSTRAINT rule_set_status_check;

-- ---------------------------------------------------------------- 2. approval completeness and withdrawn carries no approval
ALTER TABLE rules.rule_set DROP CONSTRAINT ck_rule_set_approved_complete;
ALTER TABLE rules.rule_set ADD CONSTRAINT ck_rule_set_approved_complete CHECK (
  status IN ('draft','withdrawn') OR (approved_by IS NOT NULL AND approved_at IS NOT NULL) OR org_id IS NULL) NOT VALID;
ALTER TABLE rules.rule_set VALIDATE CONSTRAINT ck_rule_set_approved_complete;
ALTER TABLE rules.rule_set ADD CONSTRAINT ck_rule_set_withdrawn_unapproved CHECK (
  status <> 'withdrawn' OR (approved_by IS NULL AND approved_at IS NULL)) NOT VALID;
ALTER TABLE rules.rule_set VALIDATE CONSTRAINT ck_rule_set_withdrawn_unapproved;

-- ---------------------------------------------------------------- 3. the freeze covers withdrawn
-- approved rule sets are immutable except approved -> superseded and effective_to; a withdrawn rule set is immutable
CREATE OR REPLACE FUNCTION rules.tg_rule_set_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'withdrawn' THEN
    RAISE EXCEPTION 'withdrawn rule set % v% is immutable; create a new version', OLD.name, OLD.version USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status IN ('approved', 'superseded') THEN
    IF NOT (
      (NEW.status = OLD.status OR (OLD.status = 'approved' AND NEW.status = 'superseded'))
      AND NEW.name = OLD.name AND NEW.version = OLD.version AND NEW.effective_from = OLD.effective_from
      AND NEW.source_citation IS NOT DISTINCT FROM OLD.source_citation
      AND NEW.owner_pack_id IS NOT DISTINCT FROM OLD.owner_pack_id
      AND NEW.approved_by IS NOT DISTINCT FROM OLD.approved_by
      AND NEW.approved_at IS NOT DISTINCT FROM OLD.approved_at) THEN
      RAISE EXCEPTION 'approved rule set % v% is immutable; create a new version', OLD.name, OLD.version USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
