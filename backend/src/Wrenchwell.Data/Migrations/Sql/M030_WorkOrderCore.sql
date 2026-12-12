-- M030 (Run 3 round R1a, Work module: WOM-02, WOM-03, WOM-04, WOM-05, WOM-08, WOM-41, WOM-42; Functional Spec Work Orders
-- v1 sections 4.1, 4.2, 5, 6.1 and 6.5; architecture addendum section 4 leaves the exact numbering to the build: this is
-- the work order core the addendum lists as M031, numbered by build order). Additive only.
-- Seven tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns, client_time and device_id. Every foreign key carries
-- org_id, so a row only ever references rows of its own organization. Nothing is deleted: work order records are
-- corrected by addenda, settings are relabelled, hidden or deactivated.
-- 1. app.work_order: the order header. status CHECK in the 11 codes of spec 6.1; closeout_level CHECK in the four fixed
--    levels (a snapshot of the type's level at creation); number unique per organization (numbering sequence
--    work_order, widened in M029) and qr_code unique per organization, both immutable. request_id,
--    parent_work_order_id, parent_step_id, pm_schedule_id and requester_contact_id are nullable with NO foreign key yet
--    (their tables come in later rounds). Completion, close and cost columns are maintained by the closeout round.
--    tg_work_order_closed_freeze: once OLD.status = 'closed' the row is sealed (WW001); the only permitted change is the
--    reopen (status to in_progress, reopen_count + 1, row_version, updated_at, updated_by), and none at all when the
--    closeout level is regulated_inspection or the order's type is marked regulated (regulated records take addenda only).
-- 2. app.work_order_asset: one line per asset of the order (a single-asset order has one line). tg_work_order_child_sealed
--    rejects an insert or update while the parent order is closed (WW001); the function is shared by later child tables.
-- 3. app.work_order_status_event: one row per transition (occurred and recorded time, late entry, reason, actor).
--    Append-only: ww_app holds SELECT and INSERT only (no UPDATE), and tg_reject_update stops an update by any role.
-- 4. app.work_order_type_setting, app.work_order_priority_setting, app.work_order_status_setting: the organization's
--    settings of the configuration list values Work order type and Work order priority, and of the 11 statuses (label,
--    hidden). Seeded per organization from the configuration baseline.
-- 5. app.work_order_clock: the response clock of an order (spec 6.5; rule_type 'minutes' plus parameters jsonb with
--    basis and target_minutes). Behaviour arrives in round R1b; the table exists now so R1b needs no migration.

CREATE TABLE app.work_order (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  provisional_alias text CHECK (provisional_alias IS NULL OR char_length(provisional_alias) BETWEEN 1 AND 60),
  title text CHECK (char_length(title) BETWEEN 3 AND 200) NOT NULL,
  description text CHECK (description IS NULL OR char_length(description) BETWEEN 1 AND 4000),
  site_id uuid NOT NULL,
  location_id uuid NOT NULL,
  type_id uuid NOT NULL,
  closeout_level text CHECK (closeout_level IN ('routine','breakdown','safety_critical','regulated_inspection')) NOT NULL,
  priority_id uuid NOT NULL,
  status text DEFAULT 'draft' CHECK (status IN ('draft','pending_approval','approved','planned','scheduled','in_progress','on_hold','completed','closed','cancelled','declined')) NOT NULL,
  prior_status text CHECK (prior_status IS NULL OR prior_status IN ('approved','planned','scheduled','in_progress')),
  safety_flag boolean DEFAULT false NOT NULL,
  safety_flag_overridden_by uuid,
  safety_flag_override_reason text CHECK (safety_flag_override_reason IS NULL OR char_length(safety_flag_override_reason) BETWEEN 1 AND 1000),
  planned_work boolean DEFAULT false NOT NULL,
  broke_into_schedule boolean,
  source text DEFAULT 'manual' CHECK (source IN ('request','manual','template','failed_step','pm','follow_up','import')) NOT NULL,
  request_id uuid,
  parent_work_order_id uuid,
  parent_step_id uuid,
  pm_schedule_id uuid,
  generated boolean DEFAULT false NOT NULL,
  imported boolean DEFAULT false NOT NULL,
  kpi_excluded boolean DEFAULT false NOT NULL,
  requester_user_id uuid,
  requester_contact_id uuid,
  contact_user_id uuid,
  due_date date,
  scheduled_start timestamptz,
  scheduled_end timestamptz,
  estimated_hours numeric(9,2) CHECK (estimated_hours IS NULL OR estimated_hours >= 0),
  estimated_cost numeric(14,2) CHECK (estimated_cost IS NULL OR estimated_cost >= 0),
  qr_code text CHECK (qr_code ~ '^[A-Za-z0-9_-]{12}$') NOT NULL,
  first_completed_at timestamptz,
  last_completed_at timestamptz,
  first_closed_at timestamptz,
  last_closed_at timestamptz,
  reopen_count integer DEFAULT 0 CHECK (reopen_count >= 0) NOT NULL,
  labor_cost numeric(14,2) CHECK (labor_cost IS NULL OR labor_cost >= 0),
  parts_cost numeric(14,2) CHECK (parts_cost IS NULL OR parts_cost >= 0),
  other_cost numeric(14,2) CHECK (other_cost IS NULL OR other_cost >= 0),
  total_cost numeric(14,2) CHECK (total_cost IS NULL OR total_cost >= 0),
  cost_frozen_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order ADD CONSTRAINT pk_work_order PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT uq_work_order_number UNIQUE (org_id, number);
ALTER TABLE app.work_order ADD CONSTRAINT uq_work_order_qr_code UNIQUE (org_id, qr_code);
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_hold_prior CHECK (status <> 'on_hold' OR prior_status IS NOT NULL);
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_safety_override CHECK ((safety_flag_overridden_by IS NULL) = (safety_flag_override_reason IS NULL));
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_schedule_order CHECK (scheduled_start IS NULL OR scheduled_end IS NULL OR scheduled_end >= scheduled_start);
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_completed_order CHECK (first_completed_at IS NULL OR last_completed_at IS NULL OR last_completed_at >= first_completed_at);
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_closed_order CHECK (first_closed_at IS NULL OR last_closed_at IS NULL OR last_closed_at >= first_closed_at);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_location_id FOREIGN KEY (org_id, location_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_type_id FOREIGN KEY (org_id, type_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_priority_id FOREIGN KEY (org_id, priority_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_safety_flag_overridden_by FOREIGN KEY (org_id, safety_flag_overridden_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_requester_user_id FOREIGN KEY (org_id, requester_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_contact_user_id FOREIGN KEY (org_id, contact_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_status ON app.work_order (org_id, status);
CREATE INDEX ix_work_order_site_status ON app.work_order (org_id, site_id, status);
CREATE INDEX ix_work_order_location_id ON app.work_order (org_id, location_id);
CREATE INDEX ix_work_order_type_id ON app.work_order (org_id, type_id);
CREATE INDEX ix_work_order_priority_id ON app.work_order (org_id, priority_id);
CREATE INDEX ix_work_order_due_date ON app.work_order (org_id, due_date) WHERE due_date IS NOT NULL;
CREATE INDEX ix_work_order_created_at ON app.work_order (org_id, created_at DESC);
CREATE INDEX ix_work_order_safety_flag_overridden_by ON app.work_order (org_id, safety_flag_overridden_by) WHERE safety_flag_overridden_by IS NOT NULL;
CREATE INDEX ix_work_order_requester_user_id ON app.work_order (org_id, requester_user_id) WHERE requester_user_id IS NOT NULL;
CREATE INDEX ix_work_order_contact_user_id ON app.work_order (org_id, contact_user_id) WHERE contact_user_id IS NOT NULL;
CREATE INDEX ix_work_order_request_id ON app.work_order (org_id, request_id) WHERE request_id IS NOT NULL;
CREATE INDEX ix_work_order_parent_work_order_id ON app.work_order (org_id, parent_work_order_id) WHERE parent_work_order_id IS NOT NULL;
CREATE INDEX ix_work_order_pm_schedule_id ON app.work_order (org_id, pm_schedule_id) WHERE pm_schedule_id IS NOT NULL;
ALTER TABLE app.work_order ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('number', 'qr_code', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. work_order_asset
CREATE TABLE app.work_order_asset (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  asset_id uuid NOT NULL,
  sequence integer CHECK (sequence >= 1) NOT NULL,
  equipment_identifier text CHECK (equipment_identifier IS NULL OR char_length(equipment_identifier) BETWEEN 1 AND 100),
  asset_safety_snapshot boolean DEFAULT false NOT NULL,
  outcome text CHECK (outcome IS NULL OR outcome IN ('not_done','done','failed','not_applicable')),
  failure_occurred_at timestamptz,
  failure_time_unknown boolean DEFAULT false NOT NULL,
  notes text CHECK (notes IS NULL OR char_length(notes) BETWEEN 1 AND 2000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_asset ADD CONSTRAINT pk_work_order_asset PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_asset ADD CONSTRAINT uq_work_order_asset_asset UNIQUE (org_id, work_order_id, asset_id);
ALTER TABLE app.work_order_asset ADD CONSTRAINT uq_work_order_asset_sequence UNIQUE (org_id, work_order_id, sequence);
ALTER TABLE app.work_order_asset ADD CONSTRAINT ck_work_order_asset_failure_time CHECK (NOT (failure_time_unknown AND failure_occurred_at IS NOT NULL));
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
CREATE INDEX ix_work_order_asset_asset_id ON app.work_order_asset (org_id, asset_id);
ALTER TABLE app.work_order_asset ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_asset FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_asset AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_asset FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_asset TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_asset FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_asset FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_asset FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_asset FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'asset_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. work_order_status_event (append-only)
CREATE TABLE app.work_order_status_event (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  from_status text CHECK (from_status IS NULL OR from_status IN ('draft','pending_approval','approved','planned','scheduled','in_progress','on_hold','completed','closed','cancelled','declined')),
  to_status text CHECK (to_status IN ('draft','pending_approval','approved','planned','scheduled','in_progress','on_hold','completed','closed','cancelled','declined')) NOT NULL,
  transition text CHECK (transition IN ('create','submit','approve','decline','plan','schedule','unschedule','start','hold','release','complete','return','close','reopen','cancel','import')) NOT NULL,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(late_reason) BETWEEN 1 AND 1000),
  reason_id uuid,
  reason_text text CHECK (reason_text IS NULL OR char_length(reason_text) BETWEEN 1 AND 200),
  actor_user_id uuid,
  actor_kind text DEFAULT 'human' CHECK (actor_kind IN ('human','import','rule','system')) NOT NULL,
  source text CHECK (source IS NULL OR char_length(source) BETWEEN 1 AND 40),
  bulk_operation_id uuid,
  exemption boolean DEFAULT false NOT NULL,
  signature_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT pk_work_order_status_event PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT ck_work_order_status_event_late_reason CHECK (NOT late_entry OR late_reason IS NOT NULL);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT ck_work_order_status_event_human_actor CHECK (actor_kind <> 'human' OR actor_user_id IS NOT NULL);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT ck_work_order_status_event_change CHECK (from_status IS DISTINCT FROM to_status);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT fk_work_order_status_event_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT fk_work_order_status_event_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT fk_work_order_status_event_reason_id FOREIGN KEY (org_id, reason_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_status_event ADD CONSTRAINT fk_work_order_status_event_actor_user_id FOREIGN KEY (org_id, actor_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_status_event_order ON app.work_order_status_event (org_id, work_order_id, recorded_at DESC);
CREATE INDEX ix_work_order_status_event_reason_id ON app.work_order_status_event (org_id, reason_id) WHERE reason_id IS NOT NULL;
CREATE INDEX ix_work_order_status_event_actor_user_id ON app.work_order_status_event (org_id, actor_user_id) WHERE actor_user_id IS NOT NULL;
ALTER TABLE app.work_order_status_event ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_status_event FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_status_event AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_status_event FROM PUBLIC;
GRANT SELECT, INSERT ON app.work_order_status_event TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_status_event FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_status_event FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_status_event FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_status_event FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.work_order_status_event FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- ---------------------------------------------------------------- 4. settings
CREATE TABLE app.work_order_type_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  type_value_id uuid NOT NULL,
  closeout_level text CHECK (closeout_level IN ('routine','breakdown','safety_critical','regulated_inspection')) NOT NULL,
  verification_required boolean DEFAULT false NOT NULL,
  approval_required boolean DEFAULT false NOT NULL,
  planned_default boolean DEFAULT false NOT NULL,
  regulated boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_type_setting ADD CONSTRAINT pk_work_order_type_setting PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_type_setting ADD CONSTRAINT uq_work_order_type_setting_value UNIQUE (org_id, type_value_id);
ALTER TABLE app.work_order_type_setting ADD CONSTRAINT fk_work_order_type_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_type_setting ADD CONSTRAINT fk_work_order_type_setting_type_value_id FOREIGN KEY (org_id, type_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_type_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_type_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_type_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_type_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_type_setting TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_type_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_type_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_type_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_type_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('type_value_id');

CREATE TABLE app.work_order_priority_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  priority_value_id uuid NOT NULL,
  response_target_minutes integer CHECK (response_target_minutes IS NULL OR response_target_minutes >= 1),
  clock_basis text DEFAULT 'wall' CHECK (clock_basis IN ('wall','business')) NOT NULL,
  breach_action text DEFAULT 'notify_supervisor' CHECK (breach_action IN ('notify_supervisor','escalate')) NOT NULL,
  emergency boolean DEFAULT false NOT NULL,
  rank smallint CHECK (rank >= 1) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_priority_setting ADD CONSTRAINT pk_work_order_priority_setting PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_priority_setting ADD CONSTRAINT uq_work_order_priority_setting_value UNIQUE (org_id, priority_value_id);
ALTER TABLE app.work_order_priority_setting ADD CONSTRAINT fk_work_order_priority_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_priority_setting ADD CONSTRAINT fk_work_order_priority_setting_priority_value_id FOREIGN KEY (org_id, priority_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_priority_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_priority_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_priority_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_priority_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_priority_setting TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_priority_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_priority_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_priority_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_priority_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('priority_value_id');

CREATE TABLE app.work_order_status_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  status text CHECK (status IN ('draft','pending_approval','approved','planned','scheduled','in_progress','on_hold','completed','closed','cancelled','declined')) NOT NULL,
  label text CHECK (char_length(label) BETWEEN 1 AND 60) NOT NULL,
  hidden boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_status_setting ADD CONSTRAINT pk_work_order_status_setting PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_status_setting ADD CONSTRAINT uq_work_order_status_setting_status UNIQUE (org_id, status);
ALTER TABLE app.work_order_status_setting ADD CONSTRAINT fk_work_order_status_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_status_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_status_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_status_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_status_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_status_setting TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_status_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_status_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_status_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_status_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('status');

-- ---------------------------------------------------------------- 5. work_order_clock
CREATE TABLE app.work_order_clock (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  priority_value_id uuid,
  rule_type text DEFAULT 'minutes' CHECK (rule_type IN ('minutes')) NOT NULL,
  parameters jsonb DEFAULT '{}'::jsonb NOT NULL,
  state text DEFAULT 'not_started' CHECK (state IN ('not_started','running','paused','stopped','breached')) NOT NULL,
  started_at timestamptz,
  paused_at timestamptz,
  resumed_at timestamptz,
  counted_minutes numeric(12,2) DEFAULT 0 CHECK (counted_minutes >= 0) NOT NULL,
  stopped_at timestamptz,
  response_met_at timestamptz,
  breached_at timestamptz,
  calendar_fallback boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_clock ADD CONSTRAINT pk_work_order_clock PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT uq_work_order_clock_order UNIQUE (org_id, work_order_id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_parameters CHECK (jsonb_typeof(parameters) = 'object');
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_state_times CHECK ((state = 'not_started' OR started_at IS NOT NULL) AND (state <> 'paused' OR paused_at IS NOT NULL) AND (state <> 'stopped' OR stopped_at IS NOT NULL) AND (state <> 'breached' OR breached_at IS NOT NULL));
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_priority_value_id FOREIGN KEY (org_id, priority_value_id) REFERENCES app.config_list_value (org_id, id);
CREATE INDEX ix_work_order_clock_running ON app.work_order_clock (org_id, state) WHERE state = 'running';
CREATE INDEX ix_work_order_clock_priority_value_id ON app.work_order_clock (org_id, priority_value_id) WHERE priority_value_id IS NOT NULL;
ALTER TABLE app.work_order_clock ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_clock FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_clock AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_clock FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_clock TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_clock FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id');

-- ---------------------------------------------------------------- seal triggers
-- a closed work order is sealed: the only permitted change is the reopen (status to in_progress, reopen_count + 1, with
-- row_version, updated_at and updated_by), and none when the record is regulated (closeout level regulated_inspection or
-- a type marked regulated): regulated records take addenda only. Corrections of a sealed order are addenda (closeout round).
CREATE FUNCTION app.tg_work_order_closed_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE reopen_cols text[] := ARRAY['status','reopen_count','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status <> 'closed' THEN
    RETURN NEW;
  END IF;
  IF OLD.closeout_level = 'regulated_inspection' OR EXISTS (
       SELECT 1 FROM app.work_order_type_setting s WHERE s.org_id = OLD.org_id AND s.type_value_id = OLD.type_id AND s.regulated) THEN
    RAISE EXCEPTION 'a closed regulated work order cannot change; record an addendum' USING ERRCODE = 'WW001';
  END IF;
  IF NEW.status <> 'in_progress' OR NEW.reopen_count <> OLD.reopen_count + 1
     OR (to_jsonb(NEW) - reopen_cols) IS DISTINCT FROM (to_jsonb(OLD) - reopen_cols) THEN
    RAISE EXCEPTION 'a closed work order is sealed; only a reopen may change it (record an addendum otherwise)' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_closed_freeze BEFORE UPDATE ON app.work_order
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_closed_freeze();

-- a child row of a closed work order cannot be inserted or updated (WW001). The parent row is read FOR SHARE so a close
-- committing at the same moment is serialized with the child write. Shared by later child tables (each has work_order_id).
CREATE FUNCTION app.tg_work_order_child_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE parent_status text;
BEGIN
  SELECT w.status INTO parent_status FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.work_order_id FOR SHARE;
  IF parent_status = 'closed' THEN
    RAISE EXCEPTION 'work order % is closed; its % rows cannot change (record an addendum)', NEW.work_order_id, TG_TABLE_NAME USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_asset
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();
