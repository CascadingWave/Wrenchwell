-- M057 (Run 4 Gate 4 fixes; fix catalogue dev_scratch\briefs\g4_fixes.md). ONE file shared by the three fix streams: each stream
-- appends its own section below. Additive only; M001-M056 are not edited (functions are replaced with CREATE OR REPLACE, CHECKs are
-- dropped and re-added under the same name). Nothing is deleted.

-- ================================================================ Stream 1 (scheduling, inspections, reminders, clocks, sites)
-- S1.1 G4-A1 (CSE-A1; PM3 separation of duties): app.pm_schedule.protected_editors uuid[] NOT NULL DEFAULT '{}' lists every person
--      who changed a protected attribute (the C# list ProtectedNames: interval, hard maximum, earliest allowed, citation, targets,
--      triggers, ...) of the PM while it was a Draft. A regulated Draft is activated only by a holder of scheduling.approve who is
--      neither its author (created_by) nor one of these people (403 pm_separation_of_duties). No null element
--      (ck_pm_schedule_protected_editors, 23514). Append-only (tg_pm_schedule_protected_editors, WW001): an UPDATE may add people,
--      never remove one, so the record of who shaped the regulated content cannot be cleared before activation. No foreign key on
--      array elements (the service writes the actor id of the request).
-- S1.2 G4-A4 (CSE-A4; conservative K97, WOM-50 AC2): an entered (existing) certificate is inserted PASSED, not sealed, and a DIFFERENT
--      person holding scheduling.approve seals it through the same seal path (passed > sealed, already permitted since M051).
--      ck_inspection_instance_entered becomes "source <> 'entered' OR state IN ('passed','sealed')" (rows entered before M057 stay
--      sealed and valid). app.tg_inspection_instance_state (CREATE OR REPLACE of the M052 function; every UPDATE rule and the K98
--      pre-use INSERT case unchanged): an entered instance is INSERTED passed only (WW001 otherwise), so no path inserts a
--      self-sealed entered certificate. ck_inspection_instance_sealed still demands sealed_at and sealed_by exactly when sealed.
-- Locks: pm_schedule gains one column with a constant default (catalog only, no rewrite), one CHECK (one scan of app.pm_schedule under
-- ACCESS EXCLUSIVE; small table) and one trigger. inspection_instance: the CHECK is re-added NOT VALID and then validated (SHARE
-- UPDATE EXCLUSIVE during the scan, writes continue); the function replacement takes no table lock.

-- ---------------------------------------------------------------- S1.1 pm_schedule.protected_editors (G4-A1)
ALTER TABLE app.pm_schedule ADD COLUMN protected_editors uuid[] NOT NULL DEFAULT '{}';
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_protected_editors CHECK (array_position(protected_editors, NULL) IS NULL);

CREATE FUNCTION app.tg_pm_schedule_protected_editors() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NOT (NEW.protected_editors @> OLD.protected_editors) THEN
    RAISE EXCEPTION 'PM %: the people who edited protected attributes are recorded and cannot be removed', OLD.number USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_pm_schedule_protected_editors BEFORE UPDATE OF protected_editors ON app.pm_schedule
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_schedule_protected_editors();

-- ---------------------------------------------------------------- S1.2 entered certificates are inserted passed (G4-A4)
ALTER TABLE app.inspection_instance DROP CONSTRAINT ck_inspection_instance_entered;
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_entered CHECK (source <> 'entered' OR state IN ('passed','sealed')) NOT VALID;
ALTER TABLE app.inspection_instance VALIDATE CONSTRAINT ck_inspection_instance_entered;

CREATE OR REPLACE FUNCTION app.tg_inspection_instance_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    -- K98: the pre-use submission's instance is the operator's own record, inserted sealed (all pass) or failed (a step failed)
    IF NEW.source = 'preuse_submission' AND NEW.tier = 'preuse' AND NEW.state IN ('sealed','failed') THEN
      RETURN NEW;
    END IF;
    -- G4-A4 (K97): an entered certificate starts Passed; a different person with scheduling.approve seals it (passed > sealed)
    IF NEW.source = 'entered' THEN
      IF NEW.state <> 'passed' THEN
        RAISE EXCEPTION 'inspection %: an entered certificate starts Passed, not %', NEW.number, NEW.state USING ERRCODE = 'WW001';
      END IF;
      RETURN NEW;
    END IF;
    -- IS1 / retest: a generated item starts Due (or Scheduled when its order already is)
    IF NEW.state NOT IN ('due','scheduled') THEN
      RAISE EXCEPTION 'inspection %: a new instance starts Due, not %', NEW.number, NEW.state USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  -- IS9: the expired flag is set once; never changed, never cleared
  IF OLD.expired_at IS NOT NULL AND NEW.expired_at IS DISTINCT FROM OLD.expired_at THEN
    RAISE EXCEPTION 'inspection %: the expiry is recorded once and cannot change', OLD.number USING ERRCODE = 'WW001';
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN (
       'due>scheduled','scheduled>due','due>performed','scheduled>performed','performed>passed','performed>failed','passed>sealed',
       -- the result submit writes the final state in one statement (IS4 + IS5 + IS6, or IS4 + IS7)
       'due>passed','due>failed','due>sealed','scheduled>passed','scheduled>failed','scheduled>sealed','performed>sealed') THEN
    RAISE EXCEPTION 'inspection %: % to % is not a permitted transition', OLD.number, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ================================================================ Stream 2 (automation and CSV)
-- S2.1 G4-B3 (CSE-B3; K138 safeguards re-checked at execution time): before every attempt and before each non-notify action the engine
--      re-reads the record and re-runs the refusals (rule still enabled on the run's version, scope, regulated, safety priority, the
--      enabler's verbs). A refusal found then ends the PENDING run SKIPPED with its reason (rule_disabled, denied_regulated,
--      denied_safeguard, denied_scope, denied_permission; ck_automation_run_reason already accepts these for skipped).
--      app.tg_automation_run_state (CREATE OR REPLACE of the M055 function; every other rule unchanged): a pending run becomes executed,
--      failed or skipped (once); skipped, like failed, needs no action still pending. Done actions of the run stay done.
-- S2.2 G4-B4 (CSE-B4; K135/K138 SQL backstop): ck_automation_rule_version_set_field (23514): a set_field action of a version names the
--      field priority, the one field a rule may set (never a status, a clock, a due date). The action kind allow-list stays in
--      ck_automation_rule_version_actions (M055); the targets and the safeguards stay in code. New immutable helper
--      app.automation_set_field_valid(jsonb), EXECUTE granted to ww_app like the M055 helpers.
-- Locks: the function replacement takes no table lock; the CHECK is added NOT VALID and then validated (SHARE UPDATE EXCLUSIVE during
-- the scan of app.automation_rule_version, writes continue).

-- ---------------------------------------------------------------- S2.1 a pending run may end skipped (G4-B3)
CREATE OR REPLACE FUNCTION app.tg_automation_run_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE progress_cols text[] := ARRAY['row_version','updated_at','updated_by',
    'outcome','reason_code','attempts','next_attempt_at','started_at','finished_at','error_text','result'];
  p app.automation_run%ROWTYPE;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.caused_by_run_id IS NOT NULL THEN
      SELECT * INTO p FROM app.automation_run WHERE org_id = NEW.org_id AND id = NEW.caused_by_run_id;
      IF NOT FOUND THEN
        RAISE EXCEPTION 'automation run: the run that caused the event is not a run of the organization'
          USING ERRCODE = '23503', CONSTRAINT = 'ck_automation_run_caused_by';
      END IF;
      IF NEW.depth <> p.depth + 1 OR p.rule_id IS NULL OR NOT (NEW.chain_rule_ids @> (p.chain_rule_ids || p.rule_id)) THEN
        RAISE EXCEPTION 'automation run: the chain is the parent''s chain plus the parent''s rule, one level deeper (parent depth %)', p.depth
          USING ERRCODE = 'WW001';
      END IF;
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.outcome <> 'pending' THEN
    RAISE EXCEPTION 'automation run %: a % run is final and never changes', OLD.id, OLD.outcome USING ERRCODE = 'WW001';
  END IF;
  -- G4-B3: a refusal found at execution time ends the pending run skipped
  IF NEW.outcome NOT IN ('pending','executed','failed','skipped') THEN
    RAISE EXCEPTION 'automation run %: a pending run becomes executed, failed or skipped, not %', OLD.id, NEW.outcome USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - progress_cols) IS DISTINCT FROM (to_jsonb(OLD) - progress_cols) THEN
    RAISE EXCEPTION 'automation run %: only the progress of a pending run may change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF NEW.attempts < OLD.attempts THEN
    RAISE EXCEPTION 'automation run %: attempts never go down', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF NEW.outcome <> 'pending' THEN
    IF EXISTS (SELECT 1 FROM app.automation_run_action a WHERE a.org_id = OLD.org_id AND a.run_id = OLD.id AND a.state = 'pending') THEN
      RAISE EXCEPTION 'automation run %: an action is still pending', OLD.id USING ERRCODE = 'WW001';
    END IF;
    IF NEW.outcome = 'executed'
       AND EXISTS (SELECT 1 FROM app.automation_run_action a WHERE a.org_id = OLD.org_id AND a.run_id = OLD.id AND a.state = 'failed') THEN
      RAISE EXCEPTION 'automation run %: a run with a failed action is not executed', OLD.id USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- S2.2 set_field names only the allow-listed field (G4-B4)
CREATE FUNCTION app.automation_set_field_valid(a jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
  SELECT jsonb_typeof(a) <> 'array'
      OR NOT EXISTS (SELECT 1 FROM jsonb_array_elements(a) e
                     WHERE jsonb_typeof(e) = 'object'
                       AND (e ->> 'kind') = 'set_field'
                       AND ((e -> 'params' ->> 'field') IS NULL OR (e -> 'params' ->> 'field') NOT IN ('priority')))
$$;
GRANT EXECUTE ON FUNCTION app.automation_set_field_valid(jsonb) TO ww_app;
ALTER TABLE app.automation_rule_version ADD CONSTRAINT ck_automation_rule_version_set_field CHECK (app.automation_set_field_valid(actions)) NOT VALID;
ALTER TABLE app.automation_rule_version VALIDATE CONSTRAINT ck_automation_rule_version_set_field;

-- ================================================================ Stream 3 (planning, work orders, projects, availability)
-- S3.1 G4-C5 (CSE-C5; SC3, SC10): an override is a warn-mode hard maximum passed on a move WHATEVER the reason (the flag follows the
--      guards, not the reason). A manual move (drag, dialog or bulk; a person or a service account) still needs its reason, so
--      ck_schedule_change_override keeps the reason for those move kinds; a rule, import or system move needs none (SC10).
--      Dropped and re-added under the same name; rows written before M057 all carry a reason and stay valid.
-- Locks: the CHECK is re-added NOT VALID and then validated (SHARE UPDATE EXCLUSIVE during the scan of app.schedule_change, writes
-- continue); the DROP takes a brief ACCESS EXCLUSIVE (catalog only).

-- ---------------------------------------------------------------- S3.1 the override flag follows the guards (G4-C5)
ALTER TABLE app.schedule_change DROP CONSTRAINT ck_schedule_change_override;
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_override CHECK (
  NOT override OR (outcome = 'moved' AND 'hard_max_warned' = ANY (guards)
                   AND (reason_code IS NOT NULL OR reason_text IS NOT NULL OR move_kind IN ('rule','import','system')))) NOT VALID;
ALTER TABLE app.schedule_change VALIDATE CONSTRAINT ck_schedule_change_override;
