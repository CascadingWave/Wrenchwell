-- M039 (Run 3 round R5a: WOM-12, WOM-17, WOM-19, WOM-21, WOM-22, WOM-08 AC3, MOB-09; Functional Spec Work Orders v1
-- sections 4.2, 5, 6.4 and 7.5; Addendum D14, D15; R5a contract forks F68, F69, F70, F72). Additive only; M001-M038 are
-- not edited. Five tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns, and client_time and device_id (all but labor_rate,
-- which is office configuration). Every foreign key carries org_id, so a row only ever references rows of its own
-- organization. Nothing is deleted.
-- 1. app.time_entry (F68; spec 6.4 TE1-TE3): one person's time on one order. entry_kind timer (started, then stopped) or
--    manual (inserted stopped). role_id is the person's role at the time (the rate key), rate_snapshot_usd the hourly rate
--    of that role at the time (NULL = no rate: shown "Rate missing", never 0) with labor_rate_id naming the rate row.
--    occurred_at is user-entered (site zone on screen), recorded_at the server clock (never editable); late_entry carries a
--    reason. ux_time_entry_running: one running timer per user. limit_notified_at marks the one notice to the owner when a
--    running timer passed the rule workorders.time timer_max_hours. tg_time_entry_frozen (WW001): a stopped entry never
--    changes; a fix is a time_entry_correction row. Sealed with the order.
-- 2. app.time_entry_correction (F68; spec 6.4 TE4, TE5; MOB-09): append-only. kind request ("Ask for a fix": the owner's
--    reason, no values) or correction (the original values snapshot, the new values and the reason, by a person with
--    work_orders.correct). The entry's shown state (correction requested, corrected) is derived from these rows. The key
--    carries the order, so a correction only names an entry of its own order. Sealed with the order (a Closed order takes
--    an addendum instead, Closeout spec).
-- 3. app.labor_rate (F68; spec 5 "Labor rate": none seeded): rate per role in USD per hour from effective_from. The rate,
--    role and date never change (WW003); a wrong rate is deactivated and entered again. One active rate per role and date.
--    Configuration, not a work order child: not sealed, not a record type.
-- 4. app.work_order_part_line (F70; D15 placeholder): description, quantity, unit, unit_cost_usd (NULL = "Not available",
--    never 0), item_ref (the future catalogue reference), non_catalogue with review_flag (set whenever non_catalogue),
--    state planned or used, source entered. No stock, reservation or availability column by design. Sealed with the order.
-- 5. app.work_order_other_cost (F70): description, category (config list "Other cost category"), amount_usd, occurred and
--    recorded time, entered_by. Sealed with the order.
-- Existing tables (additive):
-- 6. app.asset_status_event (F69; D14): source (NULL = an existing manual row; manual, work_order, out_of_service, import)
--    and work_order_id. A work order downtime row carries source work_order and its order, and the order's asset line names
--    the same asset. The keys are added NOT VALID and then validated (every existing row is NULL, so the check is trivial).
-- 7. app.work_order_asset (F72; WOM-08 AC3): removed_at, removed_by, removal_reason (all three or none). A removed line is
--    kept (never deleted). uq_work_order_asset_asset (M030, referenced by inspection_record) stays, so adding the same asset
--    back to the order restores its removed line rather than inserting a second one. ix_work_order_asset_failed bounds the
--    asset history query (F73: recent failed lines of an asset).
-- Rule set workorders.time, config list "Other cost category" (new and existing organizations) and the record types
-- (time_entry, time_entry_correction, work_order_part_line, work_order_other_cost following work_order) are seeded by
-- SystemSeeder and the Config baseline, not here.

-- ---------------------------------------------------------------- 1. labor_rate (referenced by time_entry)
CREATE TABLE app.labor_rate (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  role_id uuid NOT NULL,
  rate_per_hour_usd numeric(14,2) CHECK (rate_per_hour_usd >= 0) NOT NULL,
  effective_from date NOT NULL,
  active boolean DEFAULT true NOT NULL,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.labor_rate ADD CONSTRAINT pk_labor_rate PRIMARY KEY (org_id, id);
ALTER TABLE app.labor_rate ADD CONSTRAINT fk_labor_rate_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.labor_rate ADD CONSTRAINT fk_labor_rate_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
-- one active rate per role and effective date
CREATE UNIQUE INDEX ux_labor_rate_role_from ON app.labor_rate (org_id, role_id, effective_from) WHERE active;
CREATE INDEX ix_labor_rate_role_id ON app.labor_rate (org_id, role_id, effective_from DESC);
ALTER TABLE app.labor_rate ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.labor_rate FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.labor_rate AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.labor_rate FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.labor_rate TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.labor_rate FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.labor_rate FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.labor_rate FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- a rate row never changes its meaning (a rate change is a new row; a closed order keeps its snapshot)
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.labor_rate FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'role_id', 'rate_per_hour_usd', 'effective_from', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. time_entry
CREATE TABLE app.time_entry (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  user_id uuid NOT NULL,
  role_id uuid,
  entry_kind text CHECK (entry_kind IN ('timer','manual')) NOT NULL,
  state text DEFAULT 'running' CHECK (state IN ('running','stopped')) NOT NULL,
  started_at timestamptz,
  ended_at timestamptz,
  duration_minutes integer CHECK (duration_minutes IS NULL OR duration_minutes > 0),
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  stop_recorded_at timestamptz,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(btrim(late_reason)) BETWEEN 1 AND 500),
  labor_rate_id uuid,
  rate_snapshot_usd numeric(14,2) CHECK (rate_snapshot_usd IS NULL OR rate_snapshot_usd >= 0),
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 1000),
  entered_by uuid NOT NULL,
  limit_notified_at timestamptz,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.time_entry ADD CONSTRAINT pk_time_entry PRIMARY KEY (org_id, id);
-- the key a correction names its entry by (order and entry together)
ALTER TABLE app.time_entry ADD CONSTRAINT uq_time_entry_order UNIQUE (org_id, work_order_id, id);
-- a running entry is a timer that has started and not ended; a stopped entry has its duration
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_running CHECK (state <> 'running' OR (entry_kind = 'timer' AND ended_at IS NULL AND duration_minutes IS NULL AND stop_recorded_at IS NULL));
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_stopped CHECK (state <> 'stopped' OR duration_minutes IS NOT NULL);
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_timer CHECK (entry_kind <> 'timer' OR (started_at IS NOT NULL AND (state = 'running' OR (ended_at IS NOT NULL AND stop_recorded_at IS NOT NULL))));
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_span CHECK (ended_at IS NULL OR (started_at IS NOT NULL AND ended_at > started_at));
-- spec 2.4: a late entry carries its reason, and a reason only on a late entry
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_late CHECK (late_entry = (late_reason IS NOT NULL));
-- the rate snapshot and the rate row it came from go together (both NULL = "Rate missing")
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_rate CHECK ((labor_rate_id IS NULL) = (rate_snapshot_usd IS NULL));
ALTER TABLE app.time_entry ADD CONSTRAINT ck_time_entry_limit_notified CHECK (limit_notified_at IS NULL OR entry_kind = 'timer');
ALTER TABLE app.time_entry ADD CONSTRAINT fk_time_entry_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.time_entry ADD CONSTRAINT fk_time_entry_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.time_entry ADD CONSTRAINT fk_time_entry_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.time_entry ADD CONSTRAINT fk_time_entry_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.time_entry ADD CONSTRAINT fk_time_entry_labor_rate_id FOREIGN KEY (org_id, labor_rate_id) REFERENCES app.labor_rate (org_id, id);
ALTER TABLE app.time_entry ADD CONSTRAINT fk_time_entry_entered_by FOREIGN KEY (org_id, entered_by) REFERENCES app.app_user (org_id, id);
-- TE1: one running timer per user
CREATE UNIQUE INDEX ux_time_entry_running ON app.time_entry (org_id, user_id) WHERE state = 'running';
CREATE INDEX ix_time_entry_work_order_id ON app.time_entry (org_id, work_order_id, occurred_at);
CREATE INDEX ix_time_entry_user_id ON app.time_entry (org_id, user_id, occurred_at DESC);
CREATE INDEX ix_time_entry_role_id ON app.time_entry (org_id, role_id) WHERE role_id IS NOT NULL;
CREATE INDEX ix_time_entry_labor_rate_id ON app.time_entry (org_id, labor_rate_id) WHERE labor_rate_id IS NOT NULL;
CREATE INDEX ix_time_entry_entered_by ON app.time_entry (org_id, entered_by);
ALTER TABLE app.time_entry ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.time_entry FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.time_entry AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.time_entry FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.time_entry TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.time_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.time_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.time_entry FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- whose time, on which order, of which kind and at which rate never changes, not even while the timer runs (the start
-- times of a running timer stay correctable until it stops; after the stop nothing changes, tg_time_entry_frozen)
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.time_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'user_id', 'role_id', 'entry_kind', 'recorded_at', 'labor_rate_id', 'rate_snapshot_usd',
  'entered_by', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.time_entry
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- spec 6.4: an entry is never edited after stop (WW001); a fix is a time_entry_correction row. A running entry may only be
-- stopped (or marked as notified about the timer limit).
CREATE FUNCTION app.tg_time_entry_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'stopped' THEN
    RAISE EXCEPTION 'time entry % is stopped and cannot change (record a correction)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_time_entry_frozen BEFORE UPDATE ON app.time_entry
  FOR EACH ROW EXECUTE FUNCTION app.tg_time_entry_frozen();

-- ---------------------------------------------------------------- 3. time_entry_correction (append-only)
CREATE TABLE app.time_entry_correction (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  time_entry_id uuid NOT NULL,
  kind text CHECK (kind IN ('request','correction')) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 500) NOT NULL,
  original_values jsonb,
  new_values jsonb,
  actor_user_id uuid NOT NULL,
  occurred_at timestamptz DEFAULT now() NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.time_entry_correction ADD CONSTRAINT pk_time_entry_correction PRIMARY KEY (org_id, id);
-- a request carries only its reason; a correction carries the original values and the new values (JSON objects)
ALTER TABLE app.time_entry_correction ADD CONSTRAINT ck_time_entry_correction_values CHECK (
  (kind = 'request' AND original_values IS NULL AND new_values IS NULL)
  OR (kind = 'correction' AND original_values IS NOT NULL AND new_values IS NOT NULL
      AND jsonb_typeof(original_values) = 'object' AND jsonb_typeof(new_values) = 'object'));
ALTER TABLE app.time_entry_correction ADD CONSTRAINT fk_time_entry_correction_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.time_entry_correction ADD CONSTRAINT fk_time_entry_correction_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.time_entry_correction ADD CONSTRAINT fk_time_entry_correction_time_entry_id FOREIGN KEY (org_id, work_order_id, time_entry_id) REFERENCES app.time_entry (org_id, work_order_id, id);
ALTER TABLE app.time_entry_correction ADD CONSTRAINT fk_time_entry_correction_actor_user_id FOREIGN KEY (org_id, actor_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_time_entry_correction_time_entry_id ON app.time_entry_correction (org_id, time_entry_id, recorded_at);
CREATE INDEX ix_time_entry_correction_work_order_id ON app.time_entry_correction (org_id, work_order_id);
CREATE INDEX ix_time_entry_correction_actor_user_id ON app.time_entry_correction (org_id, actor_user_id);
ALTER TABLE app.time_entry_correction ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.time_entry_correction FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.time_entry_correction AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.time_entry_correction FROM PUBLIC;
GRANT SELECT, INSERT ON app.time_entry_correction TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.time_entry_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.time_entry_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.time_entry_correction FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.time_entry_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'time_entry_id');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.time_entry_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.time_entry_correction
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 4. work_order_part_line (D15 placeholder)
CREATE TABLE app.work_order_part_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  work_order_asset_id uuid,
  item_ref text CHECK (item_ref IS NULL OR char_length(btrim(item_ref)) BETWEEN 1 AND 100),
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  quantity numeric(14,3) CHECK (quantity > 0) NOT NULL,
  unit text CHECK (unit IS NULL OR char_length(btrim(unit)) BETWEEN 1 AND 20),
  unit_cost_usd numeric(14,2) CHECK (unit_cost_usd IS NULL OR unit_cost_usd >= 0),
  non_catalogue boolean DEFAULT false NOT NULL,
  review_flag boolean DEFAULT false NOT NULL,
  state text DEFAULT 'planned' CHECK (state IN ('planned','used')) NOT NULL,
  source text DEFAULT 'entered' CHECK (source IN ('entered')) NOT NULL,
  entered_by uuid NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_part_line ADD CONSTRAINT pk_work_order_part_line PRIMARY KEY (org_id, id);
-- WOM-22: a non-catalogue part is always flagged for review
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_review CHECK (NOT non_catalogue OR review_flag);
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
-- the asset line, when named, is a line of the same order
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_work_order_asset_id FOREIGN KEY (org_id, work_order_id, work_order_asset_id) REFERENCES app.work_order_asset (org_id, work_order_id, id);
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_entered_by FOREIGN KEY (org_id, entered_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_part_line_work_order_id ON app.work_order_part_line (org_id, work_order_id, created_at);
CREATE INDEX ix_work_order_part_line_work_order_asset_id ON app.work_order_part_line (org_id, work_order_asset_id) WHERE work_order_asset_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_entered_by ON app.work_order_part_line (org_id, entered_by);
-- the one-off part suggestion (search existing descriptions first, WOM-22)
CREATE INDEX ix_work_order_part_line_description ON app.work_order_part_line (org_id, lower(description) text_pattern_ops);
CREATE INDEX ix_work_order_part_line_review ON app.work_order_part_line (org_id, created_at) WHERE review_flag;
ALTER TABLE app.work_order_part_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_part_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_part_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_part_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_part_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_part_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_part_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'source', 'entered_by', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_part_line
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 5. work_order_other_cost
CREATE TABLE app.work_order_other_cost (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  category_id uuid NOT NULL,
  amount_usd numeric(14,2) CHECK (amount_usd >= 0) NOT NULL,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(btrim(late_reason)) BETWEEN 1 AND 500),
  entered_by uuid NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_other_cost ADD CONSTRAINT pk_work_order_other_cost PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_other_cost ADD CONSTRAINT ck_work_order_other_cost_late CHECK (late_entry = (late_reason IS NOT NULL));
ALTER TABLE app.work_order_other_cost ADD CONSTRAINT fk_work_order_other_cost_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_other_cost ADD CONSTRAINT fk_work_order_other_cost_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_other_cost ADD CONSTRAINT fk_work_order_other_cost_category_id FOREIGN KEY (org_id, category_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_other_cost ADD CONSTRAINT fk_work_order_other_cost_entered_by FOREIGN KEY (org_id, entered_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_other_cost_work_order_id ON app.work_order_other_cost (org_id, work_order_id, occurred_at);
CREATE INDEX ix_work_order_other_cost_category_id ON app.work_order_other_cost (org_id, category_id);
CREATE INDEX ix_work_order_other_cost_entered_by ON app.work_order_other_cost (org_id, entered_by);
ALTER TABLE app.work_order_other_cost ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_other_cost FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_other_cost AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_other_cost FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_other_cost TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_other_cost FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_other_cost FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_other_cost FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_other_cost FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'recorded_at', 'entered_by', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_other_cost
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 6. asset_status_event: source and work order (F69, D14)
ALTER TABLE app.asset_status_event ADD COLUMN source text CHECK (source IS NULL OR source IN ('manual','work_order','out_of_service','import'));
ALTER TABLE app.asset_status_event ADD COLUMN work_order_id uuid;
-- a work order row names its order, and only a work order row does (an existing row: both NULL)
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_work_order CHECK ((coalesce(source, '') = 'work_order') = (work_order_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.asset_status_event ADD CONSTRAINT fk_asset_status_event_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id) NOT VALID;
-- the asset of a work order row is on that order (an asset line of the order)
ALTER TABLE app.asset_status_event ADD CONSTRAINT fk_asset_status_event_work_order_asset FOREIGN KEY (org_id, work_order_id, asset_id) REFERENCES app.work_order_asset (org_id, work_order_id, asset_id) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_work_order;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT fk_asset_status_event_work_order_id;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT fk_asset_status_event_work_order_asset;
CREATE INDEX ix_asset_status_event_work_order_id ON app.asset_status_event (org_id, work_order_id, asset_id, effective_at) WHERE work_order_id IS NOT NULL;

-- ---------------------------------------------------------------- 7. work_order_asset: removal (F72, WOM-08 AC3) and history
ALTER TABLE app.work_order_asset ADD COLUMN removed_at timestamptz;
ALTER TABLE app.work_order_asset ADD COLUMN removed_by uuid;
ALTER TABLE app.work_order_asset ADD COLUMN removal_reason text CHECK (removal_reason IS NULL OR char_length(btrim(removal_reason)) BETWEEN 1 AND 500);
ALTER TABLE app.work_order_asset ADD CONSTRAINT ck_work_order_asset_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL) AND (removed_at IS NULL) = (removal_reason IS NULL));
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_asset_removed_by ON app.work_order_asset (org_id, removed_by) WHERE removed_by IS NOT NULL;
-- F73: the recent failed lines of an asset (asset history on the execute screen)
CREATE INDEX ix_work_order_asset_failed ON app.work_order_asset (org_id, asset_id, work_order_id) WHERE outcome = 'failed';
