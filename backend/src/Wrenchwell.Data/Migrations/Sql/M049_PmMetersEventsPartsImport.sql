-- M049 (Run 4 round R4, PM meters, events, parts and import: PMS-04, 05, 17, 18, 20 and the R3 leftovers PMS-08 AC3,
-- PMS-12 AC6, PMS-14 AC3; Functional Spec Preventive Maintenance v1 sections 4, 5.2, 5.3, 6.3, 7.6, 7.10 to 7.12, 11, 12 and
-- 13; Run 4 Architecture Addendum D7, D8, D12, D22, D25; Developer forks K47-K61). Additive only; M001-M048 are not edited
-- (M047 and M048 stay frozen: the pm_cycle trigger function is replaced here with CREATE OR REPLACE, the trigger itself is
-- unchanged).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate, tg_immutable_keys, the common audit columns, an index on every foreign key. Nothing is deleted.
-- 1. app.pm_cycle (additive): advance_snapshot (K47: the instance progress before the completion advanced it, a jsonb object
--    written at completion: last_due, next_due, hard_max, effective_due, last_completion_*, cycle_counter); reopen_count
--    (>= 0, default 0) and last_reopened_at, set together (ck_pm_cycle_reopened); cancel_cause (K48, K53) order_cancelled,
--    retired_cancelled or retired_converted on a cancelled cycle, skipped_group on a skipped one (ck_pm_cycle_cancel_cause);
--    corrected_completed_local_date and corrections (K50: a jsonb array, append-only history, default '[]'; the original
--    completed_local_date never changes; a corrected date needs at least one history element, ck_pm_cycle_corrected).
--    pm_cycle.source gains 'resume' (K54: the gap rows recorded on resume, outcome suspended_excluded, no order);
--    pm_cycle_source_check dropped and re-added under the same name with every earlier value kept.
--    app.tg_pm_cycle_frozen (CREATE OR REPLACE of the M047 function; trigger tg_a_pm_cycle_frozen unchanged). Rules:
--    a. everywhere: reopen_count never goes down; corrections is append-only (earlier elements unchanged) and grows by at most
--       one element per UPDATE (WW001).
--    b. open: changes freely (as M047).
--    c. completed -> open (K47 reopen): only for a NON-regulated cycle, only with reopen_count + 1, last_reopened_at set and
--       changed, and corrections unchanged (WW001). Regulated: refused (WW001; the completed record stays).
--    d. completed -> completed: only reopen_count, last_reopened_at, corrected_completed_local_date and corrections may
--       change (WW001). reopen_count / last_reopened_at change only on a REGULATED row, by exactly + 1 with last_reopened_at
--       set (K47 regulated: the reopen is recorded, the completion stands). corrected_completed_local_date changes only
--       together with corrections growing by exactly one element (K50).
--    e. consolidated -> skipped (K53 skipped task group): only for a non-regulated cycle consolidated into another cycle, with
--       cancel_cause 'skipped_group' and a skip_reason; only outcome, cancel_cause and the skip_* columns may change (WW001).
--    f. every other final outcome (skipped, cancelled, suppressed, missed, suspended_excluded, consolidated otherwise, completed
--       to anything else): frozen except the row version bookkeeping (WW001), exactly as M047.
-- 2. app.pm_schedule.created_actor_kind gains 'import' (K61; pm_schedule_created_actor_kind_check dropped and re-added under
--    the same name, every earlier value kept). The audit row of an import keeps its real actor (the committing user) and
--    audit source 'import_batch' (M005); audit.audit_event.actor_kind is NOT widened.
--    app.pm_change_proposal (additive): created_actor_kind (same values, 'import' included; null for rows before M049) and
--    import_batch_id (the import batch that raised the proposal, K61).
-- 3. app.pm_schedule.import_batch_id (M047 column, mutable: the last import batch that touched the PM) gets its key
--    fk_pm_schedule_import_batch_id -> pm_import_batch (same organization), NOT VALID then validated (every row is null).
-- 4. app.pm_import_batch (K61, spec 7.12): file_name 1 to 255, row_count >= 0, state previewed, committed or failed, report
--    (jsonb object, the dry-run / commit report), committed_by and committed_at together and exactly when committed
--    (ck_pm_import_batch_committed). NO file content is stored. tg_a_pm_import_batch_state (WW001): previewed -> committed and
--    previewed -> failed only; committed and failed are final (a second commit is refused; the service maps it to 409).
-- 5. app.pm_source_cursor (K57, K59): one row per organization and source (meter, event) (uq_pm_source_cursor_source, the
--    upsert target); last_position_at and last_position_id together (ck_pm_source_cursor_position; no foreign key: the id is
--    a meter_reading id or an audit_event id). tg_a_pm_source_cursor_forward (WW001): the position (at, id) never goes
--    backwards and is never cleared.
-- 6. app.pm_instance_meter (K57, K58): the meter state of one meter trigger of one PM instance. The instance is named with
--    its schedule (fk_pm_instance_meter_instance_id -> uq_pm_instance_schedule_id) and the trigger is a trigger of THAT
--    schedule (fk_pm_instance_meter_trigger_id -> the new uq_pm_trigger_schedule_id on pm_trigger). meter_id (a meter of the
--    organization; that it is the instance asset's meter is the service's check), epoch_no >= 1, baseline_value,
--    next_due_value, last_reading_value / last_reading_at together, last_reading_id (the reading consumed last, for backdated
--    re-evaluation), rate_per_day (>= 0; display only, the forecast is never the due test). One row per instance and trigger
--    (uq_pm_instance_meter_trigger). The schedule, instance, trigger and meter are immutable (WW003).
-- 7. app.pm_part_line (K60, spec 4.2 S6, D22): line_no >= 1, unique per PM among live lines (ux_pm_part_line_no_live),
--    item_code 1 to 64 (spec name item_ref; fork K60 name item_code), description 1 to 200, quantity > 0, unit 1 to 20.
--    Soft delete: retired_at and retired_by together (ck_pm_part_line_retired); a retired line is final
--    (tg_a_pm_part_line_retired, WW001).
-- 8. app.work_order_part_line (REUSE, additive, K60): source gains 'pm' (a line copied from the PM at generation;
--    work_order_part_line_source_check re-added under the same name, NOT VALID then validated); pm_part_line_id (the PM line
--    it was copied from; exactly when source is 'pm', ck_work_order_part_line_pm). entered_by stays NOT NULL: a PM line
--    names the reserved system actor (SystemActor.Id, an app_user row of every organization, provisioned deactivated).
--    tg_immutable_keys re-created with pm_part_line_id added.
-- Rule set scheduling.pm version 3 (K49) and the record types pm_part_line and pm_import_batch are seeded by SystemSeeder
-- (system-seed.json), not here. Notification type pm_change_notice exists since M048's seed (K55): nothing new.
-- Locks: pm_cycle, pm_schedule, pm_change_proposal and pm_trigger are Run 4 tables (small): columns with constant defaults
-- (catalog only), CHECKs, one unique index on pm_trigger. work_order_part_line: a nullable column (catalog only), CHECKs
-- added NOT VALID and validated (SHARE UPDATE EXCLUSIVE, no write block), one partial index on the new column (null
-- everywhere, but CREATE INDEX still scans the table once under a SHARE lock that blocks writes for the scan; flagged: the
-- table holds the part lines of Run 3 orders only). The four new tables are empty.

-- ---------------------------------------------------------------- 1. pm_cycle: reopen, snapshot, cancel cause, corrections
ALTER TABLE app.pm_cycle ADD COLUMN advance_snapshot jsonb CHECK (advance_snapshot IS NULL OR jsonb_typeof(advance_snapshot) = 'object');
ALTER TABLE app.pm_cycle ADD COLUMN reopen_count integer DEFAULT 0 CHECK (reopen_count >= 0) NOT NULL;
ALTER TABLE app.pm_cycle ADD COLUMN last_reopened_at timestamptz;
ALTER TABLE app.pm_cycle ADD COLUMN cancel_cause text CHECK (cancel_cause IS NULL OR cancel_cause IN ('order_cancelled','retired_cancelled','retired_converted','skipped_group'));
ALTER TABLE app.pm_cycle ADD COLUMN corrected_completed_local_date date;
ALTER TABLE app.pm_cycle ADD COLUMN corrections jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(corrections) = 'array') NOT NULL;
-- K47: a reopened cycle records when (count and time together)
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_reopened CHECK ((reopen_count = 0) = (last_reopened_at IS NULL));
-- K48 / K53: the cancel causes belong to a cancelled cycle; skipped_group to a skipped one
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_cancel_cause CHECK (
  cancel_cause IS NULL
  OR (outcome = 'cancelled' AND cancel_cause IN ('order_cancelled','retired_cancelled','retired_converted'))
  OR (outcome = 'skipped' AND cancel_cause = 'skipped_group'));
-- K50: a corrected completion date has its history
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_corrected CHECK (corrected_completed_local_date IS NULL OR jsonb_array_length(corrections) >= 1);
-- K54: gap rows recorded on resume
ALTER TABLE app.pm_cycle DROP CONSTRAINT pm_cycle_source_check;
ALTER TABLE app.pm_cycle ADD CONSTRAINT pm_cycle_source_check CHECK (source IN ('sweep','manual','catch_up','resume'));
-- the completion listener ignores a converted cycle; reads by cause
CREATE INDEX ix_pm_cycle_cancel_cause ON app.pm_cycle (org_id, pm_schedule_id) WHERE cancel_cause IS NOT NULL;

-- 6.3 + K47, K50, K53, K54: the final-outcome freeze with its permitted exceptions (WW001). Fires first (name order).
CREATE OR REPLACE FUNCTION app.tg_pm_cycle_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  reopen_cols text[] := ARRAY['reopen_count','last_reopened_at'];
  correct_cols text[] := ARRAY['corrected_completed_local_date','corrections'];
  skip_cols text[] := ARRAY['outcome','cancel_cause','skip_state','skip_reason','skip_requested_by','skip_requested_at',
                            'skip_decided_by','skip_decided_at','skip_decision_reason'];
  old_n integer := jsonb_array_length(OLD.corrections);
  new_n integer := jsonb_array_length(NEW.corrections);
  reopened boolean;
BEGIN
  -- a. everywhere: the reopen count never goes down; the correction history is append-only, one element per UPDATE
  IF NEW.reopen_count < OLD.reopen_count THEN
    RAISE EXCEPTION 'PM cycle %: the reopen count cannot go back from % to %', OLD.id, OLD.reopen_count, NEW.reopen_count USING ERRCODE = 'WW001';
  END IF;
  IF new_n < old_n OR new_n > old_n + 1 THEN
    RAISE EXCEPTION 'PM cycle %: the correction history only grows, one correction at a time', OLD.id USING ERRCODE = 'WW001';
  END IF;
  FOR k IN 0 .. old_n - 1 LOOP
    IF (NEW.corrections -> k) IS DISTINCT FROM (OLD.corrections -> k) THEN
      RAISE EXCEPTION 'PM cycle %: an earlier correction cannot change', OLD.id USING ERRCODE = 'WW001';
    END IF;
  END LOOP;

  -- b. open: as M047
  IF OLD.outcome = 'open' THEN
    RETURN NEW;
  END IF;

  IF OLD.outcome = 'completed' THEN
    -- c. K47 reopen of a non-regulated completed cycle
    IF NEW.outcome = 'open' THEN
      IF OLD.regulated THEN
        RAISE EXCEPTION 'PM cycle % is regulated and completed: the completion stands', OLD.id USING ERRCODE = 'WW001';
      END IF;
      IF NEW.reopen_count <> OLD.reopen_count + 1 OR NEW.last_reopened_at IS NULL
         OR NEW.last_reopened_at IS NOT DISTINCT FROM OLD.last_reopened_at THEN
        RAISE EXCEPTION 'PM cycle %: a reopen counts the reopen and records its time', OLD.id USING ERRCODE = 'WW001';
      END IF;
      IF new_n <> old_n THEN
        RAISE EXCEPTION 'PM cycle %: a reopen does not record a correction', OLD.id USING ERRCODE = 'WW001';
      END IF;
      RETURN NEW;
    END IF;
    IF NEW.outcome <> 'completed' THEN
      RAISE EXCEPTION 'PM cycle %: completed to % is not a permitted transition', OLD.id, NEW.outcome USING ERRCODE = 'WW001';
    END IF;
    -- d. stays completed: only the reopen record (regulated) and the correction
    IF (to_jsonb(NEW) - keep_cols - reopen_cols - correct_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols - reopen_cols - correct_cols) THEN
      RAISE EXCEPTION 'PM cycle % is completed and cannot change', OLD.id USING ERRCODE = 'WW001';
    END IF;
    reopened := NEW.reopen_count IS DISTINCT FROM OLD.reopen_count OR NEW.last_reopened_at IS DISTINCT FROM OLD.last_reopened_at;
    IF reopened THEN
      IF NOT OLD.regulated THEN
        RAISE EXCEPTION 'PM cycle %: a non-regulated completed cycle is reopened by going back to open', OLD.id USING ERRCODE = 'WW001';
      END IF;
      IF NEW.reopen_count <> OLD.reopen_count + 1 OR NEW.last_reopened_at IS NULL THEN
        RAISE EXCEPTION 'PM cycle %: a reopen counts the reopen and records its time', OLD.id USING ERRCODE = 'WW001';
      END IF;
    END IF;
    IF NEW.corrected_completed_local_date IS DISTINCT FROM OLD.corrected_completed_local_date AND new_n <> old_n + 1 THEN
      RAISE EXCEPTION 'PM cycle %: a corrected completion date is recorded with its correction history', OLD.id USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;

  -- e. K53 skipped task group: a consolidated child cycle becomes skipped
  IF OLD.outcome = 'consolidated' AND NEW.outcome = 'skipped' THEN
    IF OLD.regulated OR OLD.consolidated_into_cycle_id IS NULL
       OR NEW.cancel_cause IS DISTINCT FROM 'skipped_group' OR NEW.skip_reason IS NULL THEN
      RAISE EXCEPTION 'PM cycle %: only a non-regulated consolidated child is skipped as a group, with its reason', OLD.id USING ERRCODE = 'WW001';
    END IF;
    IF (to_jsonb(NEW) - keep_cols - skip_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols - skip_cols) THEN
      RAISE EXCEPTION 'PM cycle %: a group skip writes the outcome, the cause and the skip only', OLD.id USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;

  -- f. every other final outcome (suspended_excluded included): frozen as M047
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'PM cycle % is % and cannot change', OLD.id, OLD.outcome USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 4. pm_import_batch (created before the keys that name it)
CREATE TABLE app.pm_import_batch (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  file_name text CHECK (char_length(btrim(file_name)) BETWEEN 1 AND 255) NOT NULL,
  row_count integer CHECK (row_count >= 0) NOT NULL,
  state text DEFAULT 'previewed' CHECK (state IN ('previewed','committed','failed')) NOT NULL,
  report jsonb CHECK (jsonb_typeof(report) = 'object') NOT NULL,
  committed_by uuid,
  committed_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_import_batch ADD CONSTRAINT pk_pm_import_batch PRIMARY KEY (org_id, id);
-- committed exactly when the commit is recorded (who and when)
ALTER TABLE app.pm_import_batch ADD CONSTRAINT ck_pm_import_batch_committed CHECK (
  (state = 'committed') = (committed_at IS NOT NULL) AND (committed_at IS NULL) = (committed_by IS NULL));
ALTER TABLE app.pm_import_batch ADD CONSTRAINT fk_pm_import_batch_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_import_batch ADD CONSTRAINT fk_pm_import_batch_committed_by FOREIGN KEY (org_id, committed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_pm_import_batch_created_at ON app.pm_import_batch (org_id, created_at DESC);
CREATE INDEX ix_pm_import_batch_committed_by ON app.pm_import_batch (org_id, committed_by) WHERE committed_by IS NOT NULL;
ALTER TABLE app.pm_import_batch ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_import_batch FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_import_batch AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_import_batch FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_import_batch TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_import_batch FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_import_batch FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_import_batch FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_import_batch FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'file_name', 'row_count', 'created_at', 'created_by');

-- K61: previewed -> committed | failed; committed and failed are final (a second commit is refused) (WW001). Fires first.
CREATE FUNCTION app.tg_pm_import_batch_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state IN ('committed','failed') THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'PM import batch % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN ('previewed>committed','previewed>failed') THEN
    RAISE EXCEPTION 'PM import batch %: % to % is not a permitted transition', OLD.id, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pm_import_batch_state BEFORE UPDATE ON app.pm_import_batch
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_import_batch_state();

-- ---------------------------------------------------------------- 2. actor kind 'import'; proposal provenance
ALTER TABLE app.pm_schedule DROP CONSTRAINT pm_schedule_created_actor_kind_check;
ALTER TABLE app.pm_schedule ADD CONSTRAINT pm_schedule_created_actor_kind_check CHECK (
  created_actor_kind IS NULL OR created_actor_kind IN ('user','service_account','system_job','operator','ai','contact','rule','import'));
ALTER TABLE app.pm_change_proposal ADD COLUMN created_actor_kind text CHECK (
  created_actor_kind IS NULL OR created_actor_kind IN ('user','service_account','system_job','operator','ai','contact','rule','import'));
ALTER TABLE app.pm_change_proposal ADD COLUMN import_batch_id uuid;
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT fk_pm_change_proposal_import_batch_id FOREIGN KEY (org_id, import_batch_id) REFERENCES app.pm_import_batch (org_id, id);
CREATE INDEX ix_pm_change_proposal_import_batch_id ON app.pm_change_proposal (org_id, import_batch_id) WHERE import_batch_id IS NOT NULL;

-- ---------------------------------------------------------------- 3. pm_schedule.import_batch_id key (mutable: the last batch)
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_import_batch_id FOREIGN KEY (org_id, import_batch_id) REFERENCES app.pm_import_batch (org_id, id) NOT VALID;
ALTER TABLE app.pm_schedule VALIDATE CONSTRAINT fk_pm_schedule_import_batch_id;
CREATE INDEX ix_pm_schedule_import_batch_id ON app.pm_schedule (org_id, import_batch_id) WHERE import_batch_id IS NOT NULL;

-- ---------------------------------------------------------------- 5. pm_source_cursor
CREATE TABLE app.pm_source_cursor (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  source text CHECK (source IN ('meter','event')) NOT NULL,
  last_position_at timestamptz,
  last_position_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_source_cursor ADD CONSTRAINT pk_pm_source_cursor PRIMARY KEY (org_id, id);
-- one cursor per organization and source: the sweep's INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_source_cursor_source target
ALTER TABLE app.pm_source_cursor ADD CONSTRAINT uq_pm_source_cursor_source UNIQUE (org_id, source);
ALTER TABLE app.pm_source_cursor ADD CONSTRAINT ck_pm_source_cursor_position CHECK ((last_position_at IS NULL) = (last_position_id IS NULL));
ALTER TABLE app.pm_source_cursor ADD CONSTRAINT fk_pm_source_cursor_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_source_cursor ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_source_cursor FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_source_cursor AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_source_cursor FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_source_cursor TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_source_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_source_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_source_cursor FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_source_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('source', 'created_at', 'created_by');

-- K57 / K59: the position (at, id) never goes backwards and is never cleared (WW001). Fires first (name order).
CREATE FUNCTION app.tg_pm_source_cursor_forward() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.last_position_at IS NOT NULL
     AND (NEW.last_position_at IS NULL
          OR (NEW.last_position_at, NEW.last_position_id) < (OLD.last_position_at, OLD.last_position_id)) THEN
    RAISE EXCEPTION 'PM % cursor cannot go back', OLD.source USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pm_source_cursor_forward BEFORE UPDATE ON app.pm_source_cursor
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_source_cursor_forward();

-- ---------------------------------------------------------------- 6. pm_instance_meter
-- the key a meter state names its trigger by (a trigger of THAT schedule); pm_trigger is a Run 4 table (small)
ALTER TABLE app.pm_trigger ADD CONSTRAINT uq_pm_trigger_schedule_id UNIQUE (org_id, pm_schedule_id, id);

CREATE TABLE app.pm_instance_meter (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  instance_id uuid NOT NULL,
  trigger_id uuid NOT NULL,
  meter_id uuid NOT NULL,
  epoch_no integer CHECK (epoch_no >= 1) NOT NULL,
  baseline_value numeric NOT NULL,
  next_due_value numeric NOT NULL,
  last_reading_value numeric,
  last_reading_at timestamptz,
  last_reading_id uuid,
  rate_per_day numeric CHECK (rate_per_day IS NULL OR rate_per_day >= 0),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT pk_pm_instance_meter PRIMARY KEY (org_id, id);
-- one meter state per instance and trigger
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT uq_pm_instance_meter_trigger UNIQUE (org_id, instance_id, trigger_id);
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT ck_pm_instance_meter_last_reading CHECK ((last_reading_value IS NULL) = (last_reading_at IS NULL));
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT fk_pm_instance_meter_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT fk_pm_instance_meter_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
-- an instance of THAT schedule; a trigger of THAT schedule
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT fk_pm_instance_meter_instance_id FOREIGN KEY (org_id, pm_schedule_id, instance_id) REFERENCES app.pm_instance (org_id, pm_schedule_id, id);
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT fk_pm_instance_meter_trigger_id FOREIGN KEY (org_id, pm_schedule_id, trigger_id) REFERENCES app.pm_trigger (org_id, pm_schedule_id, id);
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT fk_pm_instance_meter_meter_id FOREIGN KEY (org_id, meter_id) REFERENCES app.meter (org_id, id);
ALTER TABLE app.pm_instance_meter ADD CONSTRAINT fk_pm_instance_meter_last_reading_id FOREIGN KEY (org_id, last_reading_id) REFERENCES app.meter_reading (org_id, id);
CREATE INDEX ix_pm_instance_meter_instance_id ON app.pm_instance_meter (org_id, pm_schedule_id, instance_id);
CREATE INDEX ix_pm_instance_meter_trigger_id ON app.pm_instance_meter (org_id, pm_schedule_id, trigger_id);
-- the meter sweep: states of the meters that received readings since the cursor
CREATE INDEX ix_pm_instance_meter_meter_id ON app.pm_instance_meter (org_id, meter_id);
CREATE INDEX ix_pm_instance_meter_last_reading_id ON app.pm_instance_meter (org_id, last_reading_id) WHERE last_reading_id IS NOT NULL;
ALTER TABLE app.pm_instance_meter ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_instance_meter FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_instance_meter AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_instance_meter FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_instance_meter TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_instance_meter FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_instance_meter FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_instance_meter FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_instance_meter FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pm_schedule_id', 'instance_id', 'trigger_id', 'meter_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 7. pm_part_line
CREATE TABLE app.pm_part_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  line_no integer CHECK (line_no >= 1) NOT NULL,
  item_code text CHECK (item_code IS NULL OR char_length(btrim(item_code)) BETWEEN 1 AND 64),
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  quantity numeric(14,3) CHECK (quantity > 0) NOT NULL,
  unit text CHECK (char_length(btrim(unit)) BETWEEN 1 AND 20) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_part_line ADD CONSTRAINT pk_pm_part_line PRIMARY KEY (org_id, id);
-- soft delete: a removed line is retired (who and when together), never deleted
ALTER TABLE app.pm_part_line ADD CONSTRAINT ck_pm_part_line_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.pm_part_line ADD CONSTRAINT fk_pm_part_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_part_line ADD CONSTRAINT fk_pm_part_line_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_part_line ADD CONSTRAINT fk_pm_part_line_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the line number is unique per PM among live lines
CREATE UNIQUE INDEX ux_pm_part_line_no_live ON app.pm_part_line (org_id, pm_schedule_id, line_no) WHERE retired_at IS NULL;
-- generation and the parts forecast read the live lines of a PM
CREATE INDEX ix_pm_part_line_pm_schedule_id ON app.pm_part_line (org_id, pm_schedule_id, line_no);
CREATE INDEX ix_pm_part_line_retired_by ON app.pm_part_line (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.pm_part_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_part_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_part_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_part_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_part_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_part_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pm_schedule_id', 'created_at', 'created_by');

-- K60: a retired line is final; only the row version bookkeeping may change (WW001). Fires first (name order).
CREATE FUNCTION app.tg_pm_part_line_retired() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.retired_at IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'PM part line % is retired and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pm_part_line_retired BEFORE UPDATE ON app.pm_part_line
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_part_line_retired();

-- ---------------------------------------------------------------- 8. work_order_part_line: lines copied from the PM
ALTER TABLE app.work_order_part_line DROP CONSTRAINT work_order_part_line_source_check;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT work_order_part_line_source_check CHECK (source IN ('entered','pm')) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT work_order_part_line_source_check;
ALTER TABLE app.work_order_part_line ADD COLUMN pm_part_line_id uuid;
-- a PM line names the PM line it was copied from (and only a PM line does)
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_pm CHECK ((source = 'pm') = (pm_part_line_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_pm;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_pm_part_line_id FOREIGN KEY (org_id, pm_part_line_id) REFERENCES app.pm_part_line (org_id, id);
CREATE INDEX ix_work_order_part_line_pm_part_line_id ON app.work_order_part_line (org_id, pm_part_line_id) WHERE pm_part_line_id IS NOT NULL;
-- the PM line is written at INSERT only and never changes (WW003)
DROP TRIGGER tg_immutable_keys ON app.work_order_part_line;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'source', 'entered_by', 'pm_part_line_id', 'created_at', 'created_by');
