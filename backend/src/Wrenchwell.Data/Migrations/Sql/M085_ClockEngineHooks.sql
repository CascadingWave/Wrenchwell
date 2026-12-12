-- M085 (Run 9 round R1, clock engine hooks: PEN-02 hour clocks, PEN-03 minimum wait, PEN-04 pause and resume by pack rule, PEN-05
-- version change by an approved action, PEN-07 clock subject generalization and event start, PEN-09 late entries; Functional Spec
-- Pack enablement R1 sections 2.2, 3, 4; Architecture Addendum Run 9 D4, D5, D28, D29; build forks K502, K503, K504).
-- Additive or relaxing only: M001-M084 are not edited. Nothing is deleted and no existing value is rewritten; existing clocks keep
-- subject_kind 'work_order' and their work order (column defaults, no UPDATE). Disclosed relaxations (addendum section 5):
--   * app.work_order_clock.work_order_id, app.work_order_clock_extension.work_order_id and app.work_order_clock_correction.work_order_id
--     become NULLable; a clock names EXACTLY one subject (ck_work_order_clock_subject); a clock without a work order carries its site.
--   * app.clock_template_version unit CHECK gains 'hours' (duration only); app.work_order_clock deadline_status CHECK gains 'paused'.
-- 1. app.work_order_clock: subject_kind, subject_id, site_id (K502), due_at (hour clocks; due_local_date still holds the site-local date
--    of due_at, K504), earliest_close_at and early_close_mode (PEN-03), last_warned_hours, last_escalated_hours (PEN-02), paused_total_days
--    (PEN-04), source_run_id (PEN-07), late_entry (SAF-K1-24), chain_depth (PEN-07 loop guard).
-- 2. app.clock_template: start_event_filter (payload equality), repeat_event_policy (earliest_wins | each_event).
-- 3. app.clock_template_version: warn_lead_hours, escalation_hours, the pause rule, the minimum wait (all-or-none). The version stays
--    frozen once published (its frozen trigger diffs every column but effective_to, so the new columns are frozen too).
-- 4. Extension and correction rows: instants for hour clocks and a key to the clock that does not need a work order (K503).
-- 5. app.work_order_clock_pause (PEN-04): one row per pause; exactly one update (the resume or the close) and frozen after.
-- 6. app.work_order_clock_version_change (PEN-05, D5): a proposed move of an open clock to another version of its template, decided by
--    another person (the row's own CHECK), one open proposal per clock.
-- 7. app.clock_event_cursor (PEN-07): the event starter's read position (operational scratch).
-- 8. app.reminder_log item types gain clock_hours_warning and clock_escalation (PEN-02 hour warnings and escalation; the M062 / M066
--    pattern). The R1b M087 draft re-asserts the same CHECK (idempotent widening, same value list).
-- Locks: ALTER TABLE ... DROP NOT NULL / ADD COLUMN with constant defaults and the CHECK re-adds (NOT VALID then VALIDATE) take ACCESS
-- EXCLUSIVE briefly on app.work_order_clock, its extension and correction tables, app.clock_template, app.clock_template_version and
-- app.reminder_log.

-- ---------------------------------------------------------------- 1. work_order_clock
ALTER TABLE app.work_order_clock ALTER COLUMN work_order_id DROP NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN subject_kind text DEFAULT 'work_order' NOT NULL;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_subject_kind CHECK (subject_kind IN ('work_order','calc_run','review_task','asset','location')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_subject_kind;
ALTER TABLE app.work_order_clock ADD COLUMN subject_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN site_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN due_at timestamptz;
ALTER TABLE app.work_order_clock ADD COLUMN earliest_close_at timestamptz;
ALTER TABLE app.work_order_clock ADD COLUMN early_close_mode text CHECK (early_close_mode IS NULL OR early_close_mode IN ('block','reason'));
ALTER TABLE app.work_order_clock ADD COLUMN last_warned_hours integer CHECK (last_warned_hours IS NULL OR last_warned_hours >= 0);
ALTER TABLE app.work_order_clock ADD COLUMN last_escalated_hours integer CHECK (last_escalated_hours IS NULL OR last_escalated_hours >= 0);
ALTER TABLE app.work_order_clock ADD COLUMN paused_total_days integer DEFAULT 0 CHECK (paused_total_days >= 0) NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN source_run_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN late_entry boolean DEFAULT false NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN chain_depth smallint DEFAULT 0 CHECK (chain_depth >= 0) NOT NULL;
-- exactly one subject: a work order clock names its order (and no subject id); any other kind names its subject and its site
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_subject CHECK (
  num_nonnulls(work_order_id, subject_id) = 1
  AND ((subject_kind = 'work_order') = (work_order_id IS NOT NULL))
  AND (work_order_id IS NOT NULL OR (site_id IS NOT NULL AND rule_type = 'deadline'))) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_subject;
-- an early-close mode comes with its earliest close instant
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_min_wait CHECK ((early_close_mode IS NULL) = (earliest_close_at IS NULL));
-- deadline_status gains paused (PEN-04): drop and re-add under the same name
ALTER TABLE app.work_order_clock DROP CONSTRAINT work_order_clock_deadline_status_check;
ALTER TABLE app.work_order_clock ADD CONSTRAINT work_order_clock_deadline_status_check CHECK (
  deadline_status IS NULL OR deadline_status IN ('running','extended','paused','satisfied','breached','closed','transferred')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT work_order_clock_deadline_status_check;
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT fk_work_order_clock_site_id;
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_source_run_id FOREIGN KEY (org_id, source_run_id) REFERENCES app.calc_run (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT fk_work_order_clock_source_run_id;
CREATE INDEX ix_work_order_clock_site_id ON app.work_order_clock (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_work_order_clock_source_run_id ON app.work_order_clock (org_id, source_run_id) WHERE source_run_id IS NOT NULL;
-- DC1 for subject clocks: a start is idempotent (subject, template, start event, chain position)
CREATE UNIQUE INDEX ux_work_order_clock_subject_start ON app.work_order_clock (org_id, subject_kind, subject_id, clock_template_id, start_event_ref, link_index)
  WHERE subject_id IS NOT NULL AND rule_type = 'deadline';
-- the hour sweep (PEN-02): open hour clocks by due instant
CREATE INDEX ix_work_order_clock_due_at_open ON app.work_order_clock (org_id, due_at) WHERE due_at IS NOT NULL AND deadline_status IN ('running','extended','breached');
-- the key the extension, correction, pause and version-change rows name (K503: a clock without a work order)
ALTER TABLE app.work_order_clock ADD CONSTRAINT uq_work_order_clock_id UNIQUE (org_id, id);
DROP TRIGGER tg_immutable_keys ON app.work_order_clock;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'rule_type', 'clock_template_id', 'link_index', 'chain_parent_clock_id', 'regulated', 'subject_kind', 'subject_id', 'site_id', 'source_run_id');

-- ---------------------------------------------------------------- 2. clock_template
-- K550 (relaxing, disclosed): a pack template code is namespaced by its pack ("test_pack.repair_30"), so the code admits dotted segments
ALTER TABLE app.clock_template DROP CONSTRAINT clock_template_code_check;
ALTER TABLE app.clock_template ADD CONSTRAINT clock_template_code_check CHECK (code ~ '^[a-z][a-z0-9_]{2,59}$' OR (code ~ '^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$' AND char_length(code) BETWEEN 3 AND 120)) NOT VALID;
ALTER TABLE app.clock_template VALIDATE CONSTRAINT clock_template_code_check;
ALTER TABLE app.clock_template ADD COLUMN start_event_filter jsonb CHECK (start_event_filter IS NULL OR jsonb_typeof(start_event_filter) = 'object');
ALTER TABLE app.clock_template ADD COLUMN repeat_event_policy text DEFAULT 'earliest_wins' CHECK (repeat_event_policy IN ('earliest_wins','each_event')) NOT NULL;

-- ---------------------------------------------------------------- 3. clock_template_version
ALTER TABLE app.clock_template_version DROP CONSTRAINT clock_template_version_unit_check;
ALTER TABLE app.clock_template_version ADD CONSTRAINT clock_template_version_unit_check CHECK (unit IN ('days','months','working_days','hours')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT clock_template_version_unit_check;
-- hours are a duration unit only (fixed date, capped and working-day rules are day rules)
ALTER TABLE app.clock_template_version DROP CONSTRAINT ck_clock_template_version_unit;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_unit CHECK (
  (kind <> 'working_days' OR unit = 'working_days') AND (kind <> 'duration' OR unit IN ('days','months','hours')) AND (unit <> 'hours' OR kind = 'duration')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_unit;
ALTER TABLE app.clock_template_version ADD COLUMN warn_lead_hours integer[] DEFAULT '{}' NOT NULL;
ALTER TABLE app.clock_template_version ADD COLUMN escalation_hours integer[] DEFAULT '{}' NOT NULL;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_hour_arrays CHECK (
  array_position(warn_lead_hours, NULL) IS NULL AND 0 < ALL (warn_lead_hours) AND array_position(escalation_hours, NULL) IS NULL AND 0 < ALL (escalation_hours));
ALTER TABLE app.clock_template_version ADD COLUMN pause_allowed boolean DEFAULT false NOT NULL;
ALTER TABLE app.clock_template_version ADD COLUMN pause_reason_required boolean DEFAULT true NOT NULL;
ALTER TABLE app.clock_template_version ADD COLUMN pause_event_code text CHECK (pause_event_code IS NULL OR char_length(btrim(pause_event_code)) BETWEEN 1 AND 120);
ALTER TABLE app.clock_template_version ADD COLUMN resume_event_code text CHECK (resume_event_code IS NULL OR char_length(btrim(resume_event_code)) BETWEEN 1 AND 120);
ALTER TABLE app.clock_template_version ADD COLUMN pause_extends_cap boolean DEFAULT false NOT NULL;
-- pause events only with a pause rule
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_pause CHECK (pause_allowed OR (pause_event_code IS NULL AND resume_event_code IS NULL));
ALTER TABLE app.clock_template_version ADD COLUMN min_wait_length integer CHECK (min_wait_length IS NULL OR min_wait_length > 0);
ALTER TABLE app.clock_template_version ADD COLUMN min_wait_unit text CHECK (min_wait_unit IS NULL OR min_wait_unit IN ('hours','days'));
ALTER TABLE app.clock_template_version ADD COLUMN early_close text CHECK (early_close IS NULL OR early_close IN ('block','reason'));
-- the minimum wait is all three fields or none
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_min_wait CHECK (
  (min_wait_length IS NULL) = (min_wait_unit IS NULL) AND (min_wait_length IS NULL) = (early_close IS NULL));

-- ---------------------------------------------------------------- 4. extension and correction rows (K503)
ALTER TABLE app.work_order_clock_extension ALTER COLUMN work_order_id DROP NOT NULL;
ALTER TABLE app.work_order_clock_extension ADD COLUMN previous_due_at timestamptz;
ALTER TABLE app.work_order_clock_extension ADD COLUMN new_due_at timestamptz;
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_clock FOREIGN KEY (org_id, clock_id) REFERENCES app.work_order_clock (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock_extension VALIDATE CONSTRAINT fk_work_order_clock_extension_clock;
ALTER TABLE app.work_order_clock_correction ALTER COLUMN work_order_id DROP NOT NULL;
ALTER TABLE app.work_order_clock_correction ADD COLUMN old_due_at timestamptz;
ALTER TABLE app.work_order_clock_correction ADD COLUMN new_due_at timestamptz;
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT fk_work_order_clock_correction_clock FOREIGN KEY (org_id, clock_id) REFERENCES app.work_order_clock (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock_correction VALIDATE CONSTRAINT fk_work_order_clock_correction_clock;

-- ---------------------------------------------------------------- 5. work_order_clock_pause (PEN-04)
CREATE TABLE app.work_order_clock_pause (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  clock_id uuid NOT NULL,
  pause_kind text CHECK (pause_kind IN ('user','event')) NOT NULL,
  pause_event_ref text CHECK (pause_event_ref IS NULL OR char_length(btrim(pause_event_ref)) BETWEEN 1 AND 200),
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 1000),
  paused_by uuid NOT NULL,
  paused_by_kind text CHECK (paused_by_kind IN ('user','system_job')) NOT NULL,
  paused_at timestamptz NOT NULL,
  resumed_by uuid,
  resumed_by_kind text CHECK (resumed_by_kind IS NULL OR resumed_by_kind IN ('user','system_job')),
  resumed_at timestamptz,
  resume_event_ref text CHECK (resume_event_ref IS NULL OR char_length(btrim(resume_event_ref)) BETWEEN 1 AND 200),
  end_kind text CHECK (end_kind IS NULL OR end_kind IN ('resume','closed')),
  days_shifted integer CHECK (days_shifted IS NULL OR days_shifted >= 0),
  due_before date,
  due_after date,
  due_at_before timestamptz,
  due_at_after timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_clock_pause ADD CONSTRAINT pk_work_order_clock_pause PRIMARY KEY (org_id, id);
-- an open pause has no end; an ended pause has its end kind, time and actor
ALTER TABLE app.work_order_clock_pause ADD CONSTRAINT ck_work_order_clock_pause_end CHECK (
  (resumed_at IS NULL) = (end_kind IS NULL) AND (resumed_at IS NULL) = (resumed_by IS NULL) AND (resumed_at IS NULL) = (resumed_by_kind IS NULL)
  AND (resumed_at IS NULL OR resumed_at >= paused_at));
ALTER TABLE app.work_order_clock_pause ADD CONSTRAINT fk_work_order_clock_pause_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_clock_pause ADD CONSTRAINT fk_work_order_clock_pause_clock_id FOREIGN KEY (org_id, clock_id) REFERENCES app.work_order_clock (org_id, id);
-- one open pause per clock (also the clock key's index)
CREATE UNIQUE INDEX ux_work_order_clock_pause_open ON app.work_order_clock_pause (org_id, clock_id) WHERE resumed_at IS NULL;
CREATE INDEX ix_work_order_clock_pause_clock_id ON app.work_order_clock_pause (org_id, clock_id, paused_at);
ALTER TABLE app.work_order_clock_pause ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_clock_pause FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_clock_pause AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_clock_pause FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_clock_pause TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_clock_pause FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_clock_pause FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_clock_pause FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock_pause FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'clock_id', 'pause_kind', 'pause_event_ref', 'reason', 'paused_by', 'paused_by_kind', 'paused_at', 'due_before', 'due_at_before', 'created_at', 'created_by');
-- exactly one update: the end of the pause (resume or close); an ended pause never changes again (WW001). Fires first (name order).
CREATE FUNCTION app.tg_work_order_clock_pause_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.resumed_at IS NOT NULL THEN
    RAISE EXCEPTION 'clock pause % has ended and cannot change', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_clock_pause_frozen';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_work_order_clock_pause_frozen BEFORE UPDATE ON app.work_order_clock_pause FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_pause_frozen();

-- ---------------------------------------------------------------- 6. work_order_clock_version_change (PEN-05, D5)
CREATE TABLE app.work_order_clock_version_change (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  clock_id uuid NOT NULL,
  from_version_id uuid NOT NULL,
  to_version_id uuid NOT NULL,
  proposed_by uuid NOT NULL,
  proposed_at timestamptz DEFAULT now() NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  due_before date NOT NULL,
  due_after date NOT NULL,
  due_at_before timestamptz,
  due_at_after timestamptz,
  shortens boolean NOT NULL,
  state text DEFAULT 'proposed' CHECK (state IN ('proposed','approved','rejected','withdrawn')) NOT NULL,
  decided_by uuid,
  decided_at timestamptz,
  decision_note text CHECK (decision_note IS NULL OR char_length(btrim(decision_note)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT pk_work_order_clock_version_change PRIMARY KEY (org_id, id);
-- separation of duties is the row's own constraint (D5, RS): the decider is never the proposer
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT ck_work_order_clock_version_change_not_proposer CHECK (decided_by IS NULL OR decided_by <> proposed_by);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT ck_work_order_clock_version_change_decision CHECK (
  (state IN ('approved','rejected')) = (decided_by IS NOT NULL) AND (state = 'proposed') = (decided_at IS NULL) AND (from_version_id <> to_version_id));
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT fk_work_order_clock_version_change_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT fk_work_order_clock_version_change_clock_id FOREIGN KEY (org_id, clock_id) REFERENCES app.work_order_clock (org_id, id);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT fk_work_order_clock_version_change_from FOREIGN KEY (org_id, from_version_id) REFERENCES app.clock_template_version (org_id, id);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT fk_work_order_clock_version_change_to FOREIGN KEY (org_id, to_version_id) REFERENCES app.clock_template_version (org_id, id);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT fk_work_order_clock_version_change_proposed_by FOREIGN KEY (org_id, proposed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_clock_version_change ADD CONSTRAINT fk_work_order_clock_version_change_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
-- one open proposal per clock
CREATE UNIQUE INDEX ux_work_order_clock_version_change_open ON app.work_order_clock_version_change (org_id, clock_id) WHERE state = 'proposed';
CREATE INDEX ix_work_order_clock_version_change_clock_id ON app.work_order_clock_version_change (org_id, clock_id, proposed_at);
CREATE INDEX ix_work_order_clock_version_change_from ON app.work_order_clock_version_change (org_id, from_version_id);
CREATE INDEX ix_work_order_clock_version_change_to ON app.work_order_clock_version_change (org_id, to_version_id);
CREATE INDEX ix_work_order_clock_version_change_proposed_by ON app.work_order_clock_version_change (org_id, proposed_by);
CREATE INDEX ix_work_order_clock_version_change_decided_by ON app.work_order_clock_version_change (org_id, decided_by) WHERE decided_by IS NOT NULL;
ALTER TABLE app.work_order_clock_version_change ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_clock_version_change FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_clock_version_change AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_clock_version_change FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_clock_version_change TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_clock_version_change FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_clock_version_change FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_clock_version_change FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock_version_change FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'clock_id', 'from_version_id', 'to_version_id', 'proposed_by', 'proposed_at', 'reason', 'due_before', 'due_after', 'due_at_before', 'due_at_after', 'shortens', 'created_at', 'created_by');
-- proposed > approved | rejected | withdrawn, once; a decided change never changes again (WW001)
CREATE FUNCTION app.tg_work_order_clock_version_change_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state <> 'proposed' THEN
    RAISE EXCEPTION 'clock version change % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_clock_version_change_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_clock_version_change_guard BEFORE UPDATE ON app.work_order_clock_version_change FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_version_change_guard();

-- ---------------------------------------------------------------- 7. clock_event_cursor (PEN-07; operational scratch)
CREATE TABLE app.clock_event_cursor (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  source text CHECK (source IN ('audit')) NOT NULL,
  last_occurred_at timestamptz,
  last_audit_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.clock_event_cursor ADD CONSTRAINT pk_clock_event_cursor PRIMARY KEY (org_id, id);
-- one cursor per organization and source
ALTER TABLE app.clock_event_cursor ADD CONSTRAINT uq_clock_event_cursor_source UNIQUE (org_id, source);
ALTER TABLE app.clock_event_cursor ADD CONSTRAINT ck_clock_event_cursor_position CHECK ((last_occurred_at IS NULL) = (last_audit_id IS NULL));
ALTER TABLE app.clock_event_cursor ADD CONSTRAINT fk_clock_event_cursor_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.clock_event_cursor ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.clock_event_cursor FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.clock_event_cursor AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.clock_event_cursor FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.clock_event_cursor TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.clock_event_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.clock_event_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.clock_event_cursor FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.clock_event_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('source', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 8. reminder item types (PEN-02)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
