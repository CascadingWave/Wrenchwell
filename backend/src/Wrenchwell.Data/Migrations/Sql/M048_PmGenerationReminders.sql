-- M048 (Run 4 round R3, PM generation, reminders and KPI facts: PMS-10, 11, 12, 16, 22; PLN-08, PLN-10, PLN-14; Functional
-- Spec Preventive Maintenance v1 sections 4.2, 6.2, 6.3, 7.2 to 7.5, 7.9, 7.13, 7.14, 11 and 13; Functional Spec Inspections
-- v1 sections 5.2 and 7.5 (the one reminder service and reminder_log); Planning v1 sections 4.5 and 7.12; Run 4 Architecture
-- Addendum D3, D10, D11, D13, D19, D25 and A7). Additive only; M001-M047 are not edited (M047 stays frozen: the pm_cycle
-- and pm_schedule changes are new statements here).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate, tg_immutable_keys, the common audit columns, an index on every foreign key. Nothing is deleted.
-- 1. app.reminder_log (Inspections 5.2, PMS-22, PLN-10, CO-4; D13): the claim-send-record row of the one reminder service.
--    uq_reminder_log_dedupe UNIQUE (org_id, item_type, item_id, threshold, due_local_date, recipient_user_id) is the claim:
--    the worker writes INSERT ... ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING BEFORE sending, so two sweeps or
--    two workers produce one reminder per threshold. item_type pm_instance, pm_cycle, clock or inspection (item_id has no
--    foreign key: it names a row of the table the type says). threshold 1 to 40 characters ("due-14", "overdue",
--    "hardmax-30", "clock-warn-7"). local_day is the site-local day of the digest. channel digest or immediate. state claimed
--    (default), sent, failed or suppressed (Inspections 5.2 RL4: covered by a later reminder, item completed, recipient lost
--    access). notification_id is the app.notification row the send created (fk_reminder_log_notification_id, same
--    organization). NO recipient address and NO message text are stored (CSE-17). tg_a_reminder_log_state (WW001): moves only
--    claimed -> sent, claimed -> failed, claimed -> suppressed and failed -> claimed (a retry re-claims the same row with
--    attempt + 1); sent and suppressed are final (only the row version bookkeeping may change); attempt never goes down.
--    ck_reminder_log_sent: sent exactly when sent_at is set; ck_reminder_log_failed: a failed row names its failure_code.
--    The item, threshold, due date, recipient, site, local day and channel are immutable (WW003).
-- 2. app.pm_kpi_definition (PM spec 4.2, 7.5, 7.13; D11, D19): versioned KPI counting rules, version unique per organization
--    (uq_pm_kpi_definition_version). Grace days (regulated, non-regulated) >= 0; the counting of cancelled, skipped, suspended
--    and consolidated outcomes is excluded, not_completed or completed_if_survivor_on_time; formula_text 1 to 1000.
--    APPEND-ONLY: ww_app SELECT and INSERT only; tg_a_pm_kpi_definition_frozen refuses every UPDATE for every role (WW001).
--    Nothing is seeded here: the service creates version 1 per organization from rule data (scheduling.pm).
-- 3. app.pm_worker_heartbeat (PM spec 7.2 item 5; D10): one row per organization (uq_pm_worker_heartbeat_org, the upsert
--    target), last_sweep_at, last_sweep_result (jsonb object), worker_instance (1 to 100). ww_app SELECT, INSERT, UPDATE.
-- 4. app.pm_cycle (additive; M047's table and triggers unchanged): the skip request (PMS-12 AC4/AC5) skip_state requested,
--    approved or rejected, skip_reason 1 to 1000, skip_requested_by / skip_requested_at together, skip_decided_by /
--    skip_decided_at together, skip_decision_reason 1 to 1000; ck_pm_cycle_skip_not_requester (the decider is never the
--    requester); ck_pm_cycle_skip_request (a skip state needs its requester, time and reason; a pending request carries no
--    decision). PLN-08 AC2: original_due_local_date (the due before a calendar exclusion moved it), exclusion_moved (a moved
--    cycle names its original due date, ck_pm_cycle_exclusion_moved), falls_on_closed_day. PMS-16: finding_note 1 to 2000.
--    tg_a_pm_cycle_frozen (M047) compares the whole row, so these columns change freely while the outcome is open (also in the
--    statement that sets a final outcome) and are frozen with the rest of the row once it is final.
-- 5. app.pm_schedule (additive): exclusion_roll forward (default), back or none (PLN-08 AC2: a non-regulated PM due on an
--    excluded day follows it; a regulated PM is only ever pulled earlier, decided by the service). tg_a_pm_schedule_state
--    (M047) compares the whole row, so a Retired schedule stays frozen including this column.
-- Notification types (pm_due_digest, pm_overdue_regulated, pm_change_notice, clock_warning), the record types reminder_log and
-- pm_kpi_definition (never purged) and rule set scheduling.pm version 2 are seeded by SystemSeeder (system-seed.json), not here.
-- Locks: pm_cycle and pm_schedule get columns with constant defaults (catalog only) and CHECKs on new columns (Run 4 tables,
-- small); the three new tables are empty.

-- ---------------------------------------------------------------- 1. reminder_log
CREATE TABLE app.reminder_log (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  item_type text CHECK (item_type IN ('pm_instance','pm_cycle','clock','inspection')) NOT NULL,
  item_id uuid NOT NULL,
  threshold text CHECK (char_length(btrim(threshold)) BETWEEN 1 AND 40) NOT NULL,
  due_local_date date NOT NULL,
  recipient_user_id uuid NOT NULL,
  site_id uuid NOT NULL,
  local_day date NOT NULL,
  channel text CHECK (channel IN ('digest','immediate')) NOT NULL,
  state text DEFAULT 'claimed' CHECK (state IN ('claimed','sent','failed','suppressed')) NOT NULL,
  claimed_at timestamptz DEFAULT now() NOT NULL,
  sent_at timestamptz,
  notification_id uuid,
  attempt integer DEFAULT 1 CHECK (attempt >= 1) NOT NULL,
  failure_code text CHECK (failure_code IS NULL OR char_length(btrim(failure_code)) BETWEEN 1 AND 40),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.reminder_log ADD CONSTRAINT pk_reminder_log PRIMARY KEY (org_id, id);
-- D13 / CR-7: the claim (one reminder per item, threshold, due date and recipient); the worker's ON CONFLICT ON CONSTRAINT target
ALTER TABLE app.reminder_log ADD CONSTRAINT uq_reminder_log_dedupe UNIQUE (org_id, item_type, item_id, threshold, due_local_date, recipient_user_id);
ALTER TABLE app.reminder_log ADD CONSTRAINT ck_reminder_log_sent CHECK ((state = 'sent') = (sent_at IS NOT NULL));
ALTER TABLE app.reminder_log ADD CONSTRAINT ck_reminder_log_failed CHECK (state <> 'failed' OR failure_code IS NOT NULL);
ALTER TABLE app.reminder_log ADD CONSTRAINT fk_reminder_log_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.reminder_log ADD CONSTRAINT fk_reminder_log_recipient_user_id FOREIGN KEY (org_id, recipient_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.reminder_log ADD CONSTRAINT fk_reminder_log_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.reminder_log ADD CONSTRAINT fk_reminder_log_notification_id FOREIGN KEY (org_id, notification_id) REFERENCES app.notification (org_id, id);
-- the digest groups one recipient's rows of one site-local day
CREATE INDEX ix_reminder_log_recipient_user_id ON app.reminder_log (org_id, recipient_user_id, local_day);
CREATE INDEX ix_reminder_log_site_id ON app.reminder_log (org_id, site_id);
CREATE INDEX ix_reminder_log_notification_id ON app.reminder_log (org_id, notification_id) WHERE notification_id IS NOT NULL;
CREATE INDEX ix_reminder_log_item ON app.reminder_log (org_id, item_type, item_id);
-- the retry sweep reads unsent rows only
CREATE INDEX ix_reminder_log_pending ON app.reminder_log (org_id, state) WHERE state IN ('claimed','failed');
ALTER TABLE app.reminder_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.reminder_log FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.reminder_log AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.reminder_log FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.reminder_log TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.reminder_log FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.reminder_log FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.reminder_log FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.reminder_log FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'item_type', 'item_id', 'threshold', 'due_local_date', 'recipient_user_id', 'site_id', 'local_day', 'channel', 'created_at', 'created_by');

-- Inspections 5.2: claimed -> sent | failed | suppressed; failed -> claimed (a retry, attempt + 1); sent and
-- suppressed are final; the attempt never goes down (WW001). Fires first (name order).
CREATE FUNCTION app.tg_reminder_log_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state IN ('sent','suppressed') THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'Reminder % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN
       ('claimed>sent','claimed>failed','claimed>suppressed','failed>claimed') THEN
    RAISE EXCEPTION 'Reminder %: % to % is not a permitted transition', OLD.id, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  IF OLD.state = 'failed' AND NEW.state = 'claimed' AND NEW.attempt <> OLD.attempt + 1 THEN
    RAISE EXCEPTION 'Reminder %: a retry counts the attempt (expected %, got %)', OLD.id, OLD.attempt + 1, NEW.attempt USING ERRCODE = 'WW001';
  END IF;
  IF NEW.attempt < OLD.attempt THEN
    RAISE EXCEPTION 'Reminder %: the attempt cannot go back from % to %', OLD.id, OLD.attempt, NEW.attempt USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_reminder_log_state BEFORE UPDATE ON app.reminder_log
  FOR EACH ROW EXECUTE FUNCTION app.tg_reminder_log_state();

-- ---------------------------------------------------------------- 2. pm_kpi_definition
CREATE TABLE app.pm_kpi_definition (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  grace_days_regulated integer CHECK (grace_days_regulated >= 0) NOT NULL,
  grace_days_nonregulated integer CHECK (grace_days_nonregulated >= 0) NOT NULL,
  count_cancelled text CHECK (count_cancelled IN ('excluded','not_completed','completed_if_survivor_on_time')) NOT NULL,
  count_skipped text CHECK (count_skipped IN ('excluded','not_completed','completed_if_survivor_on_time')) NOT NULL,
  count_suspended text CHECK (count_suspended IN ('excluded','not_completed','completed_if_survivor_on_time')) NOT NULL,
  count_consolidated text CHECK (count_consolidated IN ('excluded','not_completed','completed_if_survivor_on_time')) NOT NULL,
  effective_from date NOT NULL,
  formula_text text CHECK (char_length(btrim(formula_text)) BETWEEN 1 AND 1000) NOT NULL,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_kpi_definition ADD CONSTRAINT pk_pm_kpi_definition PRIMARY KEY (org_id, id);
-- each edit is a new version (D19: a changed definition never rewrites the snapshot a cycle stored)
ALTER TABLE app.pm_kpi_definition ADD CONSTRAINT uq_pm_kpi_definition_version UNIQUE (org_id, version);
ALTER TABLE app.pm_kpi_definition ADD CONSTRAINT fk_pm_kpi_definition_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
-- the definition in force on a date
CREATE INDEX ix_pm_kpi_definition_effective_from ON app.pm_kpi_definition (org_id, effective_from DESC, version DESC);
ALTER TABLE app.pm_kpi_definition ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_kpi_definition FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_kpi_definition AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_kpi_definition FROM PUBLIC;
GRANT SELECT, INSERT ON app.pm_kpi_definition TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_kpi_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_kpi_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_kpi_definition FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_kpi_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('version');

-- spec 4.2: a KPI definition version is immutable; no UPDATE by any role (WW001). Fires first (name order).
CREATE FUNCTION app.tg_pm_kpi_definition_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'PM KPI definition version % is immutable (save a new version)', OLD.version USING ERRCODE = 'WW001';
END $$;
CREATE TRIGGER tg_a_pm_kpi_definition_frozen BEFORE UPDATE ON app.pm_kpi_definition
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_kpi_definition_frozen();

-- ---------------------------------------------------------------- 3. pm_worker_heartbeat
CREATE TABLE app.pm_worker_heartbeat (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  last_sweep_at timestamptz DEFAULT now() NOT NULL,
  last_sweep_result jsonb CHECK (last_sweep_result IS NULL OR jsonb_typeof(last_sweep_result) = 'object'),
  worker_instance text CHECK (worker_instance IS NULL OR char_length(btrim(worker_instance)) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_worker_heartbeat ADD CONSTRAINT pk_pm_worker_heartbeat PRIMARY KEY (org_id, id);
-- one row per organization: the sweep's INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_worker_heartbeat_org DO UPDATE target
ALTER TABLE app.pm_worker_heartbeat ADD CONSTRAINT uq_pm_worker_heartbeat_org UNIQUE (org_id);
ALTER TABLE app.pm_worker_heartbeat ADD CONSTRAINT fk_pm_worker_heartbeat_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_worker_heartbeat ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_worker_heartbeat FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_worker_heartbeat AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_worker_heartbeat FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_worker_heartbeat TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_worker_heartbeat FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_worker_heartbeat FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_worker_heartbeat FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_worker_heartbeat FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('created_at', 'created_by');

-- ---------------------------------------------------------------- 4. pm_cycle: skip request, exclusion move, finding note
ALTER TABLE app.pm_cycle ADD COLUMN skip_state text CHECK (skip_state IS NULL OR skip_state IN ('requested','approved','rejected'));
ALTER TABLE app.pm_cycle ADD COLUMN skip_reason text CHECK (skip_reason IS NULL OR char_length(btrim(skip_reason)) BETWEEN 1 AND 1000);
ALTER TABLE app.pm_cycle ADD COLUMN skip_requested_by uuid;
ALTER TABLE app.pm_cycle ADD COLUMN skip_requested_at timestamptz;
ALTER TABLE app.pm_cycle ADD COLUMN skip_decided_by uuid;
ALTER TABLE app.pm_cycle ADD COLUMN skip_decided_at timestamptz;
ALTER TABLE app.pm_cycle ADD COLUMN skip_decision_reason text CHECK (skip_decision_reason IS NULL OR char_length(btrim(skip_decision_reason)) BETWEEN 1 AND 1000);
ALTER TABLE app.pm_cycle ADD COLUMN original_due_local_date date;
ALTER TABLE app.pm_cycle ADD COLUMN exclusion_moved boolean DEFAULT false NOT NULL;
ALTER TABLE app.pm_cycle ADD COLUMN falls_on_closed_day boolean DEFAULT false NOT NULL;
ALTER TABLE app.pm_cycle ADD COLUMN finding_note text CHECK (finding_note IS NULL OR char_length(btrim(finding_note)) BETWEEN 1 AND 2000);
-- PMS-12 AC5 separation of duties: the second approver is never the requester
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_skip_not_requester CHECK (skip_decided_by IS NULL OR skip_requested_by IS NULL OR skip_decided_by <> skip_requested_by);
-- who and when together; a skip state names its requester and reason; a pending request carries no decision
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_skip_request CHECK (
  (skip_requested_by IS NULL) = (skip_requested_at IS NULL)
  AND (skip_decided_by IS NULL) = (skip_decided_at IS NULL)
  AND (skip_state IS NULL OR (skip_requested_by IS NOT NULL AND skip_reason IS NOT NULL))
  AND (skip_state IS DISTINCT FROM 'requested' OR (skip_decided_by IS NULL AND skip_decision_reason IS NULL)));
-- PLN-08 AC2: a cycle moved by an exclusion names the due date it had before
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_exclusion_moved CHECK (NOT exclusion_moved OR original_due_local_date IS NOT NULL);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_skip_requested_by FOREIGN KEY (org_id, skip_requested_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_skip_decided_by FOREIGN KEY (org_id, skip_decided_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_pm_cycle_skip_requested_by ON app.pm_cycle (org_id, skip_requested_by) WHERE skip_requested_by IS NOT NULL;
CREATE INDEX ix_pm_cycle_skip_decided_by ON app.pm_cycle (org_id, skip_decided_by) WHERE skip_decided_by IS NOT NULL;
-- the second-approval queue
CREATE INDEX ix_pm_cycle_skip_pending ON app.pm_cycle (org_id, pm_schedule_id) WHERE skip_state = 'requested';

-- ---------------------------------------------------------------- 5. pm_schedule: exclusion roll
ALTER TABLE app.pm_schedule ADD COLUMN exclusion_roll text DEFAULT 'forward' CHECK (exclusion_roll IN ('forward','back','none')) NOT NULL;
