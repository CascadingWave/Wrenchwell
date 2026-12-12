-- M053 (Run 4 round R6a, planning: PLN-01, PLN-02, PLN-03, PLN-04, PLN-14 AC3, PLN-10 AC4; Functional Spec Planning v1
-- sections 2, 4.1-4.3, 5, 6, 11 and 12 (where the spec says "M051" it means this migration); Developer forks K100-K106).
-- Additive only; M001-M052 are not edited. Nothing is deleted.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate, tg_immutable_keys, the common audit columns, client_time and device_id (DE3/DE4), an index on every
-- foreign key.
-- 1. app.site_freeze_rule (K100, K105; spec 5 scheduling.freeze): a site opts in to the frozen week with ONE row per site
--    (uq_site_freeze_rule_site). No site has a row by default (no freeze configured: no flags, the screens say so). The
--    service copies the scheduling.freeze / scheduling.board rule values into a new row (freeze_weekday, freeze_local_time
--    site-local, lead_weeks >= 1, week_start_day) and a person may change them; enabled false switches the freeze off
--    (never deleted). A change applies to future freezes only: every schedule_freeze row keeps its rule_snapshot.
-- 2. app.schedule_freeze (spec 4.2, 6.1; K105): one row per site per week (uq_schedule_freeze_week (org_id, site_id,
--    week_start)). state open, frozen or elapsed (tg_a_schedule_freeze_state, WW001): a row is inserted open (FZ1) or frozen
--    (Freeze now on a week the job has not created yet); open > frozen (FZ2), frozen > open (FZ4 thaw), open or frozen >
--    elapsed (FZ5); elapsed is terminal and content-frozen. A freeze writes frozen_at and frozen_by_kind (system | human;
--    a human names the user, ck_schedule_freeze_frozen_by); a thaw writes thawed_at, thawed_by_user_id and thaw_reason
--    together (ck_schedule_freeze_thaw; kept when the week is frozen again); frozen_* change only on a freeze and thawed_*
--    only on a thaw. freeze_at, site_tz_id and rule_snapshot change only while the row is open and has never been frozen.
--    That a thaw happens before the week starts (site zone) is the service's check.
-- 3. app.schedule_freeze_item (spec 4.2): insert-only (ww_app SELECT and INSERT; tg_reject_update). UNIQUE (org_id,
--    freeze_id, work_order_id) (uq_schedule_freeze_item_order). in_snapshot true = the snapshot written at the FIRST freeze
--    (tg_schedule_freeze_item_insert, WW001: only into a frozen week that has never been thawed, so a re-freeze re-uses the
--    snapshot); in_snapshot false = the break-in marker of an order added to the frozen week afterwards (only into a frozen
--    week; the unique key makes "once per order per week" idempotent; schedule_change_id names the move when there is one).
--    That a snapshot is written in the freezing transaction only is the service's rule (not provable in SQL under EF
--    savepoints).
-- 4. app.person_availability (spec 4.3, 6.2; K104): kind working_hours (weekly_pattern jsonb object, effective_from,
--    effective_to null = open, inclusive) or leave (leave_type code of config list "Leave type", starts_local <= ends_local,
--    timestamp without time zone, site-local). state active or removed (tg_a_person_availability_state, WW001: inserted
--    active; active > removed only; removed is terminal and content-frozen); removed_by_user_id, removed_at and
--    removed_reason are set together exactly when removed (ck_person_availability_removed). reason_text is private (the
--    service shows it to scheduling.availability holders only). No overlapping ACTIVE working_hours entries for one person
--    and one site key (site_id, null = every site, compared IS NOT DISTINCT FROM): the PDM (Gate 1) allows no extensions,
--    so not an EXCLUDE (btree_gist) but constraint trigger ctrg_person_availability_no_overlap (23P01, like M006
--    ctrg_rule_value_no_overlap), serialised per person by a transaction advisory lock (READ COMMITTED).
-- 5. app.schedule_change (spec 4.1, 6.3; K100, K102): APPEND-ONLY decision log (ww_app SELECT and INSERT; tg_reject_update
--    refuses every UPDATE for every role, WW001). outcome moved | refused; move_kind drag, dialog, bulk, rule, import or
--    system; actor_kind human, system, rule or import (the work_order_status_event vocabulary; human names the user).
--    guards text[] from: hard_max_ok, hard_max_warned, hard_max_blocked, frozen_week_confirmed, capacity_warned,
--    leave_overlap_confirmed and wo_not_schedulable (SC1, the "another block guard" of spec 4.1). guard_result is the most
--    severe guard (ck_schedule_change_guard_result): wo_not_schedulable > hard_max_blocked > hard_max_warned >
--    frozen_week_confirmed > leave_overlap_confirmed > capacity_warned > hard_max_ok > none (none = no guard). refused
--    exactly when guard_result is a block guard; a moved row has to_start or is an unschedule (unschedule = true, no to_*);
--    override needs hard_max_warned, outcome moved and a reason (SC3); a hard max guard carries hard_max_local;
--    later_than_original needs original_start (the order's first ever scheduled start). The SC7 reason rule (later than
--    the original, manual kind, order not in Draft) needs the order status, which this row does not carry: it is the
--    service's check (422). The break-in reason (scheduling.freeze breakin_reason_required) is rule data: service.
-- 6. app.work_order (REUSE): ix_work_order_site_scheduled_start (org_id, site_id, scheduled_start) WHERE scheduled_start IS
--    NOT NULL, the board read and the freeze snapshot query. No new work_order column (K100): the reschedule count, the
--    last reschedule reason and the original scheduled start are derived from schedule_change.
-- Not here, by design: pm_schedule.hard_max_mode (K100) already exists as pm_schedule.hard_max_action (M047, CHECK block |
-- warn, DEFAULT 'block'); pm_cycle.frozen_schedule_flag already exists as pm_cycle.frozen_flag (M047). One owner per fact.
-- Config lists "Reschedule reason" and "Leave type" are seeded by ConfigBaseline (baseline-config.json); rule sets
-- scheduling.board, scheduling.freeze, scheduling.capacity, scheduling.reschedule (version 1), notification types and the
-- record types schedule_change, person_availability, schedule_freeze (retained, never purged) by SystemSeeder
-- (system-seed.json), not here.
-- Locks: the five new tables are empty. work_order grows: CREATE INDEX (not CONCURRENTLY: migrations run in a transaction)
-- holds a SHARE lock on app.work_order for the build (reads continue, writes wait); flagged: one scan of the table.

-- ---------------------------------------------------------------- 1. site_freeze_rule
CREATE TABLE app.site_freeze_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  enabled boolean DEFAULT true NOT NULL,
  freeze_weekday text CHECK (freeze_weekday IN ('monday','tuesday','wednesday','thursday','friday','saturday','sunday')) NOT NULL,
  freeze_local_time time NOT NULL,
  lead_weeks smallint CHECK (lead_weeks >= 1) NOT NULL,
  week_start_day text CHECK (week_start_day IN ('monday','tuesday','wednesday','thursday','friday','saturday','sunday')) NOT NULL,
  effective_from date NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.site_freeze_rule ADD CONSTRAINT pk_site_freeze_rule PRIMARY KEY (org_id, id);
-- one freeze rule per site (the opt-in row)
ALTER TABLE app.site_freeze_rule ADD CONSTRAINT uq_site_freeze_rule_site UNIQUE (org_id, site_id);
ALTER TABLE app.site_freeze_rule ADD CONSTRAINT fk_site_freeze_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.site_freeze_rule ADD CONSTRAINT fk_site_freeze_rule_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
-- the freeze job: enabled rules of the organization
CREATE INDEX ix_site_freeze_rule_enabled ON app.site_freeze_rule (org_id) WHERE enabled;
ALTER TABLE app.site_freeze_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.site_freeze_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.site_freeze_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.site_freeze_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.site_freeze_rule TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.site_freeze_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.site_freeze_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.site_freeze_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.site_freeze_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('site_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. schedule_freeze
CREATE TABLE app.schedule_freeze (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  week_start date NOT NULL,
  freeze_at timestamptz NOT NULL,
  state text DEFAULT 'open' CHECK (state IN ('open','frozen','elapsed')) NOT NULL,
  frozen_at timestamptz,
  frozen_by_kind text CHECK (frozen_by_kind IS NULL OR frozen_by_kind IN ('system','human')),
  frozen_by_user_id uuid,
  thawed_at timestamptz,
  thawed_by_user_id uuid,
  thaw_reason text CHECK (thaw_reason IS NULL OR char_length(btrim(thaw_reason)) BETWEEN 1 AND 500),
  site_tz_id text CHECK (char_length(site_tz_id) BETWEEN 1 AND 64) NOT NULL,
  rule_snapshot jsonb CHECK (jsonb_typeof(rule_snapshot) = 'object') NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.schedule_freeze ADD CONSTRAINT pk_schedule_freeze PRIMARY KEY (org_id, id);
-- one freeze per site per week
ALTER TABLE app.schedule_freeze ADD CONSTRAINT uq_schedule_freeze_week UNIQUE (org_id, site_id, week_start);
-- a frozen week has its freeze moment and who froze it (system, or a human with the user)
ALTER TABLE app.schedule_freeze ADD CONSTRAINT ck_schedule_freeze_frozen CHECK (state <> 'frozen' OR (frozen_at IS NOT NULL AND frozen_by_kind IS NOT NULL));
ALTER TABLE app.schedule_freeze ADD CONSTRAINT ck_schedule_freeze_frozen_by CHECK (
  (frozen_at IS NULL AND frozen_by_kind IS NULL AND frozen_by_user_id IS NULL)
  OR (frozen_at IS NOT NULL AND frozen_by_kind = 'system' AND frozen_by_user_id IS NULL)
  OR (frozen_at IS NOT NULL AND frozen_by_kind = 'human' AND frozen_by_user_id IS NOT NULL));
-- a thaw records who, when and why together, after a freeze
ALTER TABLE app.schedule_freeze ADD CONSTRAINT ck_schedule_freeze_thaw CHECK (
  (thawed_at IS NULL AND thawed_by_user_id IS NULL AND thaw_reason IS NULL)
  OR (thawed_at IS NOT NULL AND thawed_by_user_id IS NOT NULL AND thaw_reason IS NOT NULL AND frozen_at IS NOT NULL));
ALTER TABLE app.schedule_freeze ADD CONSTRAINT fk_schedule_freeze_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.schedule_freeze ADD CONSTRAINT fk_schedule_freeze_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.schedule_freeze ADD CONSTRAINT fk_schedule_freeze_frozen_by_user_id FOREIGN KEY (org_id, frozen_by_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.schedule_freeze ADD CONSTRAINT fk_schedule_freeze_thawed_by_user_id FOREIGN KEY (org_id, thawed_by_user_id) REFERENCES app.app_user (org_id, id);
-- site_id is covered by uq_schedule_freeze_week (org_id, site_id, week_start): the freeze screen by site and week
CREATE INDEX ix_schedule_freeze_frozen_by_user_id ON app.schedule_freeze (org_id, frozen_by_user_id) WHERE frozen_by_user_id IS NOT NULL;
CREATE INDEX ix_schedule_freeze_thawed_by_user_id ON app.schedule_freeze (org_id, thawed_by_user_id) WHERE thawed_by_user_id IS NOT NULL;
-- the freeze job: open weeks whose freeze moment has come; weeks still to elapse
CREATE INDEX ix_schedule_freeze_due ON app.schedule_freeze (org_id, freeze_at) WHERE state = 'open';
CREATE INDEX ix_schedule_freeze_live ON app.schedule_freeze (org_id, week_start) WHERE state <> 'elapsed';
ALTER TABLE app.schedule_freeze ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.schedule_freeze FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.schedule_freeze AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.schedule_freeze FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.schedule_freeze TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.schedule_freeze FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.schedule_freeze FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.schedule_freeze FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.schedule_freeze FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'site_id', 'week_start', 'created_at', 'created_by');

-- spec 6.1 (WW001; the service answers 409): FZ1 open (or frozen: Freeze now before the job created the row), FZ2 open >
-- frozen, FZ4 frozen > open (thaw), FZ5 open | frozen > elapsed; elapsed is terminal and its content is frozen. A freeze
-- writes a new frozen_at, a thaw a new thawed_at; the freeze moment, zone and rule snapshot change only before the first
-- freeze. Fires first (name order).
CREATE FUNCTION app.tg_schedule_freeze_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state NOT IN ('open','frozen') THEN
      RAISE EXCEPTION 'schedule freeze %: a new week starts Open or Frozen, not %', NEW.week_start, NEW.state USING ERRCODE = 'WW001';
    END IF;
    IF NEW.thawed_at IS NOT NULL THEN
      RAISE EXCEPTION 'schedule freeze %: a new week has no thaw', NEW.week_start USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.state = 'elapsed' THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'schedule freeze % has elapsed and cannot change', OLD.week_start USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN ('open>frozen','frozen>open','open>elapsed','frozen>elapsed') THEN
    RAISE EXCEPTION 'schedule freeze %: % to % is not a permitted transition', OLD.week_start, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  -- FZ2: a freeze records its own moment; the freeze fields change only on a freeze
  IF OLD.state = 'open' AND NEW.state = 'frozen' THEN
    IF NEW.frozen_at IS NOT DISTINCT FROM OLD.frozen_at THEN
      RAISE EXCEPTION 'schedule freeze %: a freeze records when it happened', OLD.week_start USING ERRCODE = 'WW001';
    END IF;
  ELSIF NEW.frozen_at IS DISTINCT FROM OLD.frozen_at OR NEW.frozen_by_kind IS DISTINCT FROM OLD.frozen_by_kind
        OR NEW.frozen_by_user_id IS DISTINCT FROM OLD.frozen_by_user_id THEN
    RAISE EXCEPTION 'schedule freeze %: who froze the week changes only when it is frozen', OLD.week_start USING ERRCODE = 'WW001';
  END IF;
  -- FZ4: a thaw records who, when and why; the thaw fields change only on a thaw
  IF OLD.state = 'frozen' AND NEW.state = 'open' THEN
    IF NEW.thawed_at IS NULL OR NEW.thawed_at IS NOT DISTINCT FROM OLD.thawed_at THEN
      RAISE EXCEPTION 'schedule freeze %: a thaw records who, when and why', OLD.week_start USING ERRCODE = 'WW001';
    END IF;
  ELSIF NEW.thawed_at IS DISTINCT FROM OLD.thawed_at OR NEW.thawed_by_user_id IS DISTINCT FROM OLD.thawed_by_user_id
        OR NEW.thaw_reason IS DISTINCT FROM OLD.thaw_reason THEN
    RAISE EXCEPTION 'schedule freeze %: the thaw changes only when the week is thawed', OLD.week_start USING ERRCODE = 'WW001';
  END IF;
  -- setting changes apply to future freezes only: the moment, zone and rule snapshot are fixed once the week was frozen
  IF (OLD.state <> 'open' OR OLD.frozen_at IS NOT NULL)
     AND (NEW.freeze_at IS DISTINCT FROM OLD.freeze_at OR NEW.site_tz_id IS DISTINCT FROM OLD.site_tz_id
          OR NEW.rule_snapshot IS DISTINCT FROM OLD.rule_snapshot) THEN
    RAISE EXCEPTION 'schedule freeze %: the freeze rule of a week that was frozen cannot change', OLD.week_start USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_schedule_freeze_state BEFORE INSERT OR UPDATE ON app.schedule_freeze
  FOR EACH ROW EXECUTE FUNCTION app.tg_schedule_freeze_state();

-- ---------------------------------------------------------------- 3. schedule_freeze_item (insert-only)
CREATE TABLE app.schedule_freeze_item (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  freeze_id uuid NOT NULL,
  work_order_id uuid NOT NULL,
  in_snapshot boolean DEFAULT true NOT NULL,
  schedule_change_id uuid,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT pk_schedule_freeze_item PRIMARY KEY (org_id, id);
-- an order is in a week's snapshot, or a break-in of that week, once
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT uq_schedule_freeze_item_order UNIQUE (org_id, freeze_id, work_order_id);
-- a snapshot member names no move; a break-in marker may name the move that broke in
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT ck_schedule_freeze_item_change CHECK (NOT in_snapshot OR schedule_change_id IS NULL);
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT fk_schedule_freeze_item_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT fk_schedule_freeze_item_freeze_id FOREIGN KEY (org_id, freeze_id) REFERENCES app.schedule_freeze (org_id, id);
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT fk_schedule_freeze_item_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
-- freeze_id is covered by uq_schedule_freeze_item_order
CREATE INDEX ix_schedule_freeze_item_work_order_id ON app.schedule_freeze_item (org_id, work_order_id);
ALTER TABLE app.schedule_freeze_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.schedule_freeze_item FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.schedule_freeze_item AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.schedule_freeze_item FROM PUBLIC;
GRANT SELECT, INSERT ON app.schedule_freeze_item TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.schedule_freeze_item FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.schedule_freeze_item FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.schedule_freeze_item FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.schedule_freeze_item FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'freeze_id', 'work_order_id', 'created_at', 'created_by');
-- spec 4.2: written once, never changed, for every role (WW001)
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.schedule_freeze_item FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- spec 4.2 / 6.1: the snapshot is written at the first freeze (into a Frozen week never thawed: a re-freeze re-uses it); a
-- break-in marker only into a Frozen week (WW001).
CREATE FUNCTION app.tg_schedule_freeze_item_insert() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE f_state text; f_thawed timestamptz;
BEGIN
  SELECT f.state, f.thawed_at INTO f_state, f_thawed FROM app.schedule_freeze f WHERE f.org_id = NEW.org_id AND f.id = NEW.freeze_id;
  IF NOT FOUND THEN
    RETURN NEW; -- the foreign key answers (23503)
  END IF;
  IF f_state <> 'frozen' THEN
    RAISE EXCEPTION 'schedule freeze %: members are written only to a Frozen week (state %)', NEW.freeze_id, f_state USING ERRCODE = 'WW001';
  END IF;
  IF NEW.in_snapshot AND f_thawed IS NOT NULL THEN
    RAISE EXCEPTION 'schedule freeze %: the snapshot was written at the first freeze and is re-used', NEW.freeze_id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_schedule_freeze_item_insert BEFORE INSERT ON app.schedule_freeze_item
  FOR EACH ROW EXECUTE FUNCTION app.tg_schedule_freeze_item_insert();

-- ---------------------------------------------------------------- 4. person_availability
CREATE TABLE app.person_availability (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  kind text CHECK (kind IN ('working_hours','leave')) NOT NULL,
  site_id uuid,
  effective_from date,
  effective_to date,
  weekly_pattern jsonb CHECK (weekly_pattern IS NULL OR jsonb_typeof(weekly_pattern) = 'object'),
  leave_type text CHECK (leave_type IS NULL OR char_length(leave_type) BETWEEN 1 AND 60),
  starts_local timestamp without time zone,
  ends_local timestamp without time zone,
  reason_text text CHECK (reason_text IS NULL OR char_length(btrim(reason_text)) BETWEEN 1 AND 500),
  state text DEFAULT 'active' CHECK (state IN ('active','removed')) NOT NULL,
  removed_by_user_id uuid,
  removed_at timestamptz,
  removed_reason text CHECK (removed_reason IS NULL OR char_length(btrim(removed_reason)) BETWEEN 1 AND 500),
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.person_availability ADD CONSTRAINT pk_person_availability PRIMARY KEY (org_id, id);
-- the fields of the kind: a working-hours template is effective-dated with its weekly pattern; a leave entry has its type
-- and its local start and end (end not before start)
ALTER TABLE app.person_availability ADD CONSTRAINT ck_person_availability_kind CHECK (
  (kind = 'working_hours' AND weekly_pattern IS NOT NULL AND effective_from IS NOT NULL
     AND (effective_to IS NULL OR effective_to >= effective_from)
     AND leave_type IS NULL AND starts_local IS NULL AND ends_local IS NULL)
  OR (kind = 'leave' AND leave_type IS NOT NULL AND starts_local IS NOT NULL AND ends_local IS NOT NULL AND ends_local >= starts_local
     AND weekly_pattern IS NULL AND effective_from IS NULL AND effective_to IS NULL));
-- removed exactly when the removal is recorded (who, when, why)
ALTER TABLE app.person_availability ADD CONSTRAINT ck_person_availability_removed CHECK (
  (state = 'active' AND removed_by_user_id IS NULL AND removed_at IS NULL AND removed_reason IS NULL)
  OR (state = 'removed' AND removed_by_user_id IS NOT NULL AND removed_at IS NOT NULL AND removed_reason IS NOT NULL));
ALTER TABLE app.person_availability ADD CONSTRAINT fk_person_availability_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.person_availability ADD CONSTRAINT fk_person_availability_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.person_availability ADD CONSTRAINT fk_person_availability_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.person_availability ADD CONSTRAINT fk_person_availability_removed_by_user_id FOREIGN KEY (org_id, removed_by_user_id) REFERENCES app.app_user (org_id, id);
-- availability by person and date: working-hours templates by effective date; leave by local start
CREATE INDEX ix_person_availability_user_id ON app.person_availability (org_id, user_id, kind, effective_from);
CREATE INDEX ix_person_availability_leave ON app.person_availability (org_id, user_id, starts_local, ends_local) WHERE kind = 'leave' AND state = 'active';
-- the board's capacity strip: active entries of a site (and the every-site entries) over a date range
CREATE INDEX ix_person_availability_site_id ON app.person_availability (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_person_availability_removed_by_user_id ON app.person_availability (org_id, removed_by_user_id) WHERE removed_by_user_id IS NOT NULL;
ALTER TABLE app.person_availability ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.person_availability FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.person_availability AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.person_availability FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.person_availability TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.person_availability FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.person_availability FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.person_availability FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.person_availability FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'user_id', 'kind', 'created_at', 'created_by');

-- spec 6.2 (WW001; the service answers 409): AV1 inserted Active; AV2 edits while Active; AV3 Active > Removed; Removed is
-- terminal and its content is frozen (a replacement is a new row). Fires first (name order).
CREATE FUNCTION app.tg_person_availability_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state <> 'active' THEN
      RAISE EXCEPTION 'availability entry %: a new entry starts Active, not %', NEW.id, NEW.state USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.state = 'removed' AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'availability entry % was removed and cannot change (add a new entry)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_person_availability_state BEFORE INSERT OR UPDATE ON app.person_availability
  FOR EACH ROW EXECUTE FUNCTION app.tg_person_availability_state();

-- spec 4.3 / AV1: ACTIVE working-hours templates of one person never overlap for one site key (site_id, null = every site),
-- effective ranges inclusive, open end = infinity. No btree_gist (PDM: no extensions), so a constraint trigger (23P01, the
-- exclusion-violation code) serialised per person by a transaction advisory lock: a concurrent writer waits and then sees
-- the committed row (READ COMMITTED takes a new snapshot per statement).
CREATE FUNCTION app.ctrg_person_availability_no_overlap() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.kind <> 'working_hours' OR NEW.state <> 'active' THEN
    RETURN NULL;
  END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended('person_availability:' || NEW.org_id::text || ':' || NEW.user_id::text, 0));
  IF EXISTS (SELECT 1 FROM app.person_availability p
             WHERE p.org_id = NEW.org_id AND p.user_id = NEW.user_id AND p.id <> NEW.id
               AND p.kind = 'working_hours' AND p.state = 'active' AND p.site_id IS NOT DISTINCT FROM NEW.site_id
               AND daterange(p.effective_from, p.effective_to, '[]') && daterange(NEW.effective_from, NEW.effective_to, '[]')) THEN
    RAISE EXCEPTION 'working hours of user % overlap an active entry for the same site', NEW.user_id
      USING ERRCODE = '23P01', CONSTRAINT = 'ctrg_person_availability_no_overlap';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_person_availability_no_overlap AFTER INSERT OR UPDATE ON app.person_availability
  FOR EACH ROW EXECUTE FUNCTION app.ctrg_person_availability_no_overlap();

-- ---------------------------------------------------------------- 5. schedule_change (append-only)
CREATE TABLE app.schedule_change (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  site_id uuid NOT NULL,
  outcome text CHECK (outcome IN ('moved','refused')) NOT NULL,
  unschedule boolean DEFAULT false NOT NULL,
  from_start timestamptz,
  to_start timestamptz,
  from_end timestamptz,
  to_end timestamptz,
  original_start timestamptz,
  from_assignee_user_id uuid,
  to_assignee_user_id uuid,
  from_assignee_team_id uuid,
  to_assignee_team_id uuid,
  from_due_local date,
  to_due_local date,
  site_tz_id text CHECK (char_length(site_tz_id) BETWEEN 1 AND 64) NOT NULL,
  move_kind text CHECK (move_kind IN ('drag','dialog','bulk','rule','import','system')) NOT NULL,
  later_than_original boolean DEFAULT false NOT NULL,
  reason_code text CHECK (reason_code IS NULL OR char_length(reason_code) BETWEEN 1 AND 60),
  reason_text text CHECK (reason_text IS NULL OR char_length(btrim(reason_text)) BETWEEN 1 AND 200),
  guards text[] DEFAULT '{}'::text[] NOT NULL,
  guard_result text CHECK (guard_result IN ('none','hard_max_ok','hard_max_warned','hard_max_blocked','frozen_week_confirmed',
    'capacity_warned','leave_overlap_confirmed','wo_not_schedulable')) NOT NULL,
  hard_max_local date,
  break_in boolean DEFAULT false NOT NULL,
  override boolean DEFAULT false NOT NULL,
  actor_user_id uuid,
  actor_kind text CHECK (actor_kind IN ('human','system','rule','import')) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.schedule_change ADD CONSTRAINT pk_schedule_change PRIMARY KEY (org_id, id);
-- guards are the named guards only (no null element)
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_guards CHECK (
  guards <@ ARRAY['hard_max_ok','hard_max_warned','hard_max_blocked','frozen_week_confirmed','capacity_warned',
                  'leave_overlap_confirmed','wo_not_schedulable']::text[]
  AND array_position(guards, NULL) IS NULL);
-- guard_result is the most severe guard; none = no guard
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_guard_result CHECK (guard_result = CASE
  WHEN 'wo_not_schedulable' = ANY (guards) THEN 'wo_not_schedulable'
  WHEN 'hard_max_blocked' = ANY (guards) THEN 'hard_max_blocked'
  WHEN 'hard_max_warned' = ANY (guards) THEN 'hard_max_warned'
  WHEN 'frozen_week_confirmed' = ANY (guards) THEN 'frozen_week_confirmed'
  WHEN 'leave_overlap_confirmed' = ANY (guards) THEN 'leave_overlap_confirmed'
  WHEN 'capacity_warned' = ANY (guards) THEN 'capacity_warned'
  WHEN 'hard_max_ok' = ANY (guards) THEN 'hard_max_ok'
  ELSE 'none' END);
-- a refusal is exactly a block guard (SC1, SC2); a move has its new start or is an unschedule (no new start or end)
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_outcome CHECK (
  (outcome = 'refused') = (guard_result IN ('wo_not_schedulable','hard_max_blocked'))
  AND (outcome <> 'moved' OR unschedule OR to_start IS NOT NULL)
  AND (NOT unschedule OR (to_start IS NULL AND to_end IS NULL)));
-- an end needs its start and does not precede it (D15: end = start + duration)
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_times CHECK (
  (to_end IS NULL OR (to_start IS NOT NULL AND to_end >= to_start))
  AND (from_end IS NULL OR (from_start IS NOT NULL AND from_end >= from_start)));
-- SC3: an override is a warn-mode hard maximum confirmed on a move, with a reason
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_override CHECK (
  NOT override OR (outcome = 'moved' AND 'hard_max_warned' = ANY (guards) AND (reason_code IS NOT NULL OR reason_text IS NOT NULL)));
-- a hard maximum guard cites the latest allowed date
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_hard_max CHECK (
  NOT (guards && ARRAY['hard_max_ok','hard_max_warned','hard_max_blocked']::text[]) OR hard_max_local IS NOT NULL);
-- a break-in is a move; "later than the original" needs the original
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_break_in CHECK (NOT break_in OR outcome = 'moved');
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_original CHECK (NOT later_than_original OR original_start IS NOT NULL);
-- a human actor is named
ALTER TABLE app.schedule_change ADD CONSTRAINT ck_schedule_change_human_actor CHECK (actor_kind <> 'human' OR actor_user_id IS NOT NULL);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_from_assignee_user_id FOREIGN KEY (org_id, from_assignee_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_to_assignee_user_id FOREIGN KEY (org_id, to_assignee_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_from_assignee_team_id FOREIGN KEY (org_id, from_assignee_team_id) REFERENCES app.team (org_id, id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_to_assignee_team_id FOREIGN KEY (org_id, to_assignee_team_id) REFERENCES app.team (org_id, id);
ALTER TABLE app.schedule_change ADD CONSTRAINT fk_schedule_change_actor_user_id FOREIGN KEY (org_id, actor_user_id) REFERENCES app.app_user (org_id, id);
-- the reschedule history of an order and the KPI facts (count, last reason, original start) in time order
CREATE INDEX ix_schedule_change_work_order_id ON app.schedule_change (org_id, work_order_id, created_at);
CREATE INDEX ix_schedule_change_site_id ON app.schedule_change (org_id, site_id, created_at DESC);
CREATE INDEX ix_schedule_change_from_assignee_user_id ON app.schedule_change (org_id, from_assignee_user_id) WHERE from_assignee_user_id IS NOT NULL;
CREATE INDEX ix_schedule_change_to_assignee_user_id ON app.schedule_change (org_id, to_assignee_user_id) WHERE to_assignee_user_id IS NOT NULL;
CREATE INDEX ix_schedule_change_from_assignee_team_id ON app.schedule_change (org_id, from_assignee_team_id) WHERE from_assignee_team_id IS NOT NULL;
CREATE INDEX ix_schedule_change_to_assignee_team_id ON app.schedule_change (org_id, to_assignee_team_id) WHERE to_assignee_team_id IS NOT NULL;
CREATE INDEX ix_schedule_change_actor_user_id ON app.schedule_change (org_id, actor_user_id) WHERE actor_user_id IS NOT NULL;
ALTER TABLE app.schedule_change ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.schedule_change FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.schedule_change AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.schedule_change FROM PUBLIC;
GRANT SELECT, INSERT ON app.schedule_change TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.schedule_change FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.schedule_change FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.schedule_change FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.schedule_change FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'site_id', 'created_at', 'created_by');
-- spec 4.1: a decision is never edited, for every role (WW001)
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.schedule_change FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- the break-in marker names its move (declared after schedule_change exists)
ALTER TABLE app.schedule_freeze_item ADD CONSTRAINT fk_schedule_freeze_item_schedule_change_id FOREIGN KEY (org_id, schedule_change_id) REFERENCES app.schedule_change (org_id, id);
CREATE INDEX ix_schedule_freeze_item_schedule_change_id ON app.schedule_freeze_item (org_id, schedule_change_id) WHERE schedule_change_id IS NOT NULL;

-- ---------------------------------------------------------------- 6. work_order: the board read
-- the board (site, scheduled window) and the freeze snapshot (orders scheduled in the site's week)
CREATE INDEX ix_work_order_site_scheduled_start ON app.work_order (org_id, site_id, scheduled_start) WHERE scheduled_start IS NOT NULL;
