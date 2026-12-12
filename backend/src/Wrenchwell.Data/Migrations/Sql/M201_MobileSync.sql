-- M201 (Run 8 round R2, offline core server side: MR8-12, MR8-15, MOB-09-R8; Run 8 Architecture Addendum sections 3.2,
-- 3.3, 4.5, rulings D13, D14, D28, D34, D35, R8-15, R8-17; OfflineSync spec v1 sections 3, 9, 10, 13). Additive only;
-- M001-M074 and M200 are not edited. Every NEW table: composite primary key (org_id, id), UUIDv7 id, foreign keys carry
-- org_id, RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_reject_truncate,
-- tg_immutable_keys, an index on every foreign key.
-- 1. app.mobile_sync_state (operational): one row per device and collection holding the opaque download cursor (D8).
--    Mutable (tg_bump_row_version). Rows of RETIRED devices are purged by app.purge_mobile_sync_state (SECURITY
--    DEFINER; the retention window is a PARAMETER sourced from rule data, never a literal here).
-- 2. app.mobile_sync_run (APPEND-ONLY, D34 counts only): one row per finished sync report; INSERT and SELECT grants
--    only (no UPDATE, no DELETE); purged after the window by app.purge_mobile_sync_runs (D35 default 400 d, rule data
--    mobile.sync/sync_run_retention_days).
-- 3. app.sync_quarantine_item (RETAINED, D13: quarantine, never discard): the held envelope of an operation that
--    arrived from a deactivated user, revoked device or lost authority. The body is capped at 256 KB (R8-17/OS5); no
--    file bytes are accepted at intake. The author may not decide their own item (service rule). tg_reject_delete.
-- 4. app.sync_conflict (RETAINED): device value versus server value, resolved by a planner (work_orders.edit at the
--    record's site). tg_reject_delete.
-- Locks: four new, empty tables and one additive policy on app.mobile_device; no scan or rewrite of existing data.

-- ---------------------------------------------------------------- 1. mobile_sync_state
CREATE TABLE app.mobile_sync_state (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  device_id uuid NOT NULL,
  collection text CHECK (char_length(collection) BETWEEN 1 AND 60) NOT NULL,
  cursor text CHECK (cursor IS NULL OR char_length(cursor) BETWEEN 1 AND 400),
  last_success_at timestamptz,
  last_row_count integer CHECK (last_row_count IS NULL OR last_row_count >= 0),
  horizon_days_applied integer CHECK (horizon_days_applied IS NULL OR horizon_days_applied BETWEEN 1 AND 30),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.mobile_sync_state ADD CONSTRAINT pk_mobile_sync_state PRIMARY KEY (org_id, id);
ALTER TABLE app.mobile_sync_state ADD CONSTRAINT uq_mobile_sync_state_device_collection UNIQUE (org_id, device_id, collection);
ALTER TABLE app.mobile_sync_state ADD CONSTRAINT fk_mobile_sync_state_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.mobile_sync_state ADD CONSTRAINT fk_mobile_sync_state_device FOREIGN KEY (org_id, device_id) REFERENCES app.mobile_device (org_id, id);
CREATE INDEX ix_mobile_sync_state_device ON app.mobile_sync_state (org_id, device_id);
ALTER TABLE app.mobile_sync_state ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.mobile_sync_state FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.mobile_sync_state AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
-- the state purge runs as the owner and may reach ONLY rows of retired (revoked or wiped) devices; the companion
-- read policy on app.mobile_device below lets this EXISTS see exactly those device rows and nothing else
CREATE POLICY ww_owner_state_purge ON app.mobile_sync_state AS PERMISSIVE FOR ALL TO ww_owner
  USING (EXISTS (SELECT 1 FROM app.mobile_device d WHERE d.org_id = mobile_sync_state.org_id AND d.id = mobile_sync_state.device_id AND d.status IN ('revoked', 'wiped')))
  WITH CHECK (false);
REVOKE ALL ON app.mobile_sync_state FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.mobile_sync_state TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.mobile_sync_state FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.mobile_sync_state FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.mobile_sync_state FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'device_id', 'collection', 'created_at', 'created_by');

-- M201 companion to ww_owner_state_purge (additive on the M200 table): the owner may READ retired device rows only,
-- so purge policies can name "a retired device's data" without widening the owner's reach to live devices
CREATE POLICY ww_owner_retired_device_read ON app.mobile_device AS PERMISSIVE FOR SELECT TO ww_owner
  USING (status IN ('revoked', 'wiped'));

-- ---------------------------------------------------------------- 2. mobile_sync_run (append-only)
CREATE TABLE app.mobile_sync_run (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  device_id uuid NOT NULL,
  user_id uuid NOT NULL,
  started_at timestamptz NOT NULL,
  finished_at timestamptz,
  applied_count integer CHECK (applied_count >= 0) DEFAULT 0 NOT NULL,
  conflict_count integer CHECK (conflict_count >= 0) DEFAULT 0 NOT NULL,
  rejected_count integer CHECK (rejected_count >= 0) DEFAULT 0 NOT NULL,
  quarantined_count integer CHECK (quarantined_count >= 0) DEFAULT 0 NOT NULL,
  withdrawn_count integer CHECK (withdrawn_count >= 0) DEFAULT 0 NOT NULL,
  unsynced_after integer CHECK (unsynced_after >= 0) DEFAULT 0 NOT NULL,
  app_version text CHECK (app_version IS NULL OR char_length(app_version) BETWEEN 1 AND 40),
  result text CHECK (result IN ('completed', 'partial', 'failed')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.mobile_sync_run ADD CONSTRAINT pk_mobile_sync_run PRIMARY KEY (org_id, id);
ALTER TABLE app.mobile_sync_run ADD CONSTRAINT ck_mobile_sync_run_finish CHECK (finished_at IS NULL OR finished_at >= started_at);
ALTER TABLE app.mobile_sync_run ADD CONSTRAINT fk_mobile_sync_run_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.mobile_sync_run ADD CONSTRAINT fk_mobile_sync_run_device FOREIGN KEY (org_id, device_id) REFERENCES app.mobile_device (org_id, id);
ALTER TABLE app.mobile_sync_run ADD CONSTRAINT fk_mobile_sync_run_user FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_mobile_sync_run_device ON app.mobile_sync_run (org_id, device_id, started_at);
CREATE INDEX ix_mobile_sync_run_user ON app.mobile_sync_run (org_id, user_id);
CREATE INDEX ix_mobile_sync_run_purge ON app.mobile_sync_run (started_at);
ALTER TABLE app.mobile_sync_run ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.mobile_sync_run FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.mobile_sync_run AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
-- the run purge reaches only FINISHED reports; the age window is the function's parameter (rule data, D35)
CREATE POLICY ww_owner_run_purge ON app.mobile_sync_run AS PERMISSIVE FOR ALL TO ww_owner
  USING (finished_at IS NOT NULL) WITH CHECK (false);
REVOKE ALL ON app.mobile_sync_run FROM PUBLIC;
GRANT SELECT, INSERT ON app.mobile_sync_run TO ww_app; -- append-only: no UPDATE and no DELETE for the app role
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.mobile_sync_run FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 3. sync_quarantine_item (retained)
CREATE TABLE app.sync_quarantine_item (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  device_id uuid NOT NULL,
  user_id uuid NOT NULL,
  client_operation_id text CHECK (char_length(client_operation_id) BETWEEN 1 AND 200) NOT NULL,
  op_kind text CHECK (op_kind IN ('time_entry', 'step_result', 'reading', 'note', 'photo', 'safety_ack',
                                  'signature', 'closeout', 'transition', 'stock_issue', 'other')) NOT NULL,
  method text CHECK (method IN ('POST', 'PUT', 'PATCH', 'DELETE')) NOT NULL,
  path text CHECK (char_length(path) BETWEEN 1 AND 300) NOT NULL,
  body jsonb CHECK (body IS NULL OR pg_column_size(body) <= 262144), -- 256 KB envelope cap (R8-17 / OS5)
  occurred_at timestamptz,
  client_time timestamptz,
  reason_code text CHECK (reason_code IN ('user_deactivated', 'device_revoked', 'forbidden', 'out_of_scope', 'auth_lost')) NOT NULL,
  status text CHECK (status IN ('held', 'accepted', 'rejected')) DEFAULT 'held' NOT NULL,
  decided_by uuid,
  decided_at timestamptz,
  decision_reason text CHECK (decision_reason IS NULL OR char_length(btrim(decision_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT pk_sync_quarantine_item PRIMARY KEY (org_id, id);
-- one held envelope per client operation: a replayed upload of the same envelope answers the stored row
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT uq_sync_quarantine_item_operation UNIQUE (org_id, client_operation_id);
-- a decision exactly with its stamps and reason; a held item carries none of them
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT ck_sync_quarantine_item_decided CHECK (
  ((status = 'held') = (decided_by IS NULL)) AND ((status = 'held') = (decided_at IS NULL)) AND ((status = 'held') = (decision_reason IS NULL)));
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT fk_sync_quarantine_item_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT fk_sync_quarantine_item_device FOREIGN KEY (org_id, device_id) REFERENCES app.mobile_device (org_id, id);
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT fk_sync_quarantine_item_user FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT fk_sync_quarantine_item_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_sync_quarantine_item_status ON app.sync_quarantine_item (org_id, status);
CREATE INDEX ix_sync_quarantine_item_device ON app.sync_quarantine_item (org_id, device_id);
CREATE INDEX ix_sync_quarantine_item_user ON app.sync_quarantine_item (org_id, user_id);
CREATE INDEX ix_sync_quarantine_item_decided_by ON app.sync_quarantine_item (org_id, decided_by) WHERE decided_by IS NOT NULL;
ALTER TABLE app.sync_quarantine_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.sync_quarantine_item FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.sync_quarantine_item AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.sync_quarantine_item FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.sync_quarantine_item TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.sync_quarantine_item FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.sync_quarantine_item FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.sync_quarantine_item FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.sync_quarantine_item FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'device_id', 'user_id', 'client_operation_id', 'op_kind', 'method', 'path', 'body', 'occurred_at', 'client_time', 'reason_code', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 4. sync_conflict (retained)
CREATE TABLE app.sync_conflict (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type text CHECK (char_length(record_type) BETWEEN 1 AND 60) NOT NULL,
  record_id uuid NOT NULL,
  field text CHECK (char_length(field) BETWEEN 1 AND 100) NOT NULL,
  device_value jsonb,
  server_value jsonb,
  raised_by_user_id uuid NOT NULL,
  device_id uuid NOT NULL,
  status text CHECK (status IN ('open', 'resolved_server', 'resolved_device', 'resolved_merged')) DEFAULT 'open' NOT NULL,
  resolved_by uuid,
  resolved_at timestamptz,
  resolution_reason text CHECK (resolution_reason IS NULL OR char_length(btrim(resolution_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.sync_conflict ADD CONSTRAINT pk_sync_conflict PRIMARY KEY (org_id, id);
-- a resolution exactly with its stamps and reason
ALTER TABLE app.sync_conflict ADD CONSTRAINT ck_sync_conflict_resolved CHECK (
  ((status = 'open') = (resolved_by IS NULL)) AND ((status = 'open') = (resolved_at IS NULL)) AND ((status = 'open') = (resolution_reason IS NULL)));
ALTER TABLE app.sync_conflict ADD CONSTRAINT fk_sync_conflict_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.sync_conflict ADD CONSTRAINT fk_sync_conflict_raised_by FOREIGN KEY (org_id, raised_by_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.sync_conflict ADD CONSTRAINT fk_sync_conflict_device FOREIGN KEY (org_id, device_id) REFERENCES app.mobile_device (org_id, id);
ALTER TABLE app.sync_conflict ADD CONSTRAINT fk_sync_conflict_resolved_by FOREIGN KEY (org_id, resolved_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_sync_conflict_status ON app.sync_conflict (org_id, status);
CREATE INDEX ix_sync_conflict_record ON app.sync_conflict (org_id, record_type, record_id);
CREATE INDEX ix_sync_conflict_raised_by ON app.sync_conflict (org_id, raised_by_user_id);
CREATE INDEX ix_sync_conflict_device ON app.sync_conflict (org_id, device_id);
CREATE INDEX ix_sync_conflict_resolved_by ON app.sync_conflict (org_id, resolved_by) WHERE resolved_by IS NOT NULL;
ALTER TABLE app.sync_conflict ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.sync_conflict FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.sync_conflict AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.sync_conflict FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.sync_conflict TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.sync_conflict FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.sync_conflict FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.sync_conflict FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.sync_conflict FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'record_type', 'record_id', 'field', 'device_value', 'server_value', 'raised_by_user_id', 'device_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- purge functions (SECURITY DEFINER, fixed search_path)
-- windows are PARAMETERS sourced from rule data at the call site (mobile.sync sync_run_retention_days, D35); the owner
-- policies above confine each function's reach regardless of the parameter
CREATE FUNCTION app.purge_mobile_sync_runs(p_retention_days integer) RETURNS integer
  LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, app AS $$
  WITH gone AS (
    DELETE FROM app.mobile_sync_run r
    WHERE r.finished_at IS NOT NULL AND r.started_at < now() - make_interval(days => GREATEST(p_retention_days, 1))
    RETURNING 1)
  SELECT count(*)::integer FROM gone
$$;
REVOKE ALL ON FUNCTION app.purge_mobile_sync_runs(integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.purge_mobile_sync_runs(integer) TO ww_app;

CREATE FUNCTION app.purge_mobile_sync_state(p_retirement_days integer) RETURNS integer
  LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, app AS $$
  WITH gone AS (
    DELETE FROM app.mobile_sync_state s
    WHERE EXISTS (
      SELECT 1 FROM app.mobile_device d
      WHERE d.org_id = s.org_id AND d.id = s.device_id AND d.status IN ('revoked', 'wiped')
        AND COALESCE(d.revoked_at, d.wipe_requested_at, d.updated_at) < now() - make_interval(days => GREATEST(p_retirement_days, 1)))
    RETURNING 1)
  SELECT count(*)::integer FROM gone
$$;
REVOKE ALL ON FUNCTION app.purge_mobile_sync_state(integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.purge_mobile_sync_state(integer) TO ww_app;
