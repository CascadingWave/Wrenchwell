-- M071 (Run 6 round R3, reports, dashboards and alerts: RPT-02, RPT-19, RPT-22, RPT-20, RPT-04, PLT-31; Functional Spec
-- Reporting v1 sections 5.2, 8.1, 9.1, 19; Run 6 Architecture Addendum D9, D10, D11, D21, D22, A2, A5; R3 build contract sections
-- 0, 3, 4, 5, 6, 7). Additive only: M001-M070 are not edited. Nothing is deleted and no existing value is rewritten. Every NEW
-- table follows D22 exactly as M069 and M070: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS
-- ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate,
-- tg_immutable_keys (WW003) on the mutable tables, tg_bump_row_version on the mutable tables, an index on every foreign key. Rule
-- errors of the guard triggers are WW001 with the constraint label (the API maps WW001 and WW003 to 409).
-- 1. app.saved_report (RPT-02, spec 8.1; retained, retire only): a builder definition, never data. owner_user_id (the owner edits
--    and retires it); name 1 to 80, unique per owner among active rows ignoring case and outer spaces (ux_saved_report_name, 409
--    report_name_taken); description up to 500; dataset_code (a catalog dataset code, validated by the service against the
--    allow-list); base_report_code (the catalog report it was saved from, null for builder-made); spec (a JSON object, never SQL,
--    at most 20 480 bytes, ck_saved_report_spec_size); spec_version >= 1 (the builder grammar version); visibility private |
--    shared; state active | retired, retired exactly with when, who and why (ck_saved_report_retired). tg_saved_report_guard: a
--    retirement is final, a retired report never changes again (WW001 ck_saved_report_retired_final; "Copy as new" is the way
--    back). owner_user_id, created_at and created_by immutable (WW003).
-- 2. app.dashboard (RPT-19, RPT-22, RPT-20, spec 9.1; retained, retire only): kind role_default | custom | personal_copy |
--    operations_leader. An organization dashboard (role_default, operations_leader) has no owner and is shared by construction;
--    every other kind names its owner (ck_dashboard_owner). role_id exactly for a role_default (ck_dashboard_role); one active
--    role default per role (ux_dashboard_role_default) and one active operations-leader page per organization
--    (ux_dashboard_ops_leader). copied_from_id: the dashboard a personal copy or a custom copy came from, required for a
--    personal_copy (ck_dashboard_copied_from); a personal_copy is never shared (ck_dashboard_visibility; the service answers 422
--    copy_not_shareable first). name 1 to 80 unique per owner among active rows (the organization dashboards share the null
--    owner, ux_dashboard_owner_name, 409 dashboard_name_taken); description up to 300; layout (a JSON object, at most 8 192 bytes,
--    ck_dashboard_layout_size). Retired exactly with when, who and why (ck_dashboard_retired). tg_dashboard_guard: a role_default or
--    the operations-leader page is never retired (WW001 ck_dashboard_protected = 409 dashboard_protected) and a retirement is
--    final (WW001 ck_dashboard_retired_final). kind, owner_user_id, role_id, copied_from_id, created_at and created_by immutable
--    (WW003).
-- 3. app.dashboard_tile (spec 9.1; retained): tile_kind kpi | report | list | note with exactly the reference of its kind
--    (ck_tile_ref_matches_kind: kpi = kpi_definition_id; report = saved_report_id OR report_code, one of them; list = list_code;
--    note = note_text up to 200). options (a JSON object: site, period, show_target, size; at most 2 048 bytes). position >= 0,
--    unique among the live tiles of a dashboard (ux_dashboard_tile_position; NOT deferrable: a reorder moves the tiles to free
--    positions first, or writes them in an order that never collides). Removed, not deleted: removed_at with removed_by
--    (ck_dashboard_tile_removed), once (tg_dashboard_tile_guard, WW001 ck_dashboard_tile_removed_final). The live tile cap
--    (reporting.dashboard.max_tiles, default 12) is rule data, checked by the service. dashboard_id, tile_kind and the references
--    immutable (WW003): a different source is a new tile.
-- 4. app.report_share (RPT-02, RPT-22, spec 8.1; retained): one audience line of a saved report OR a dashboard, exactly one
--    (ck_report_share_one_target); share_kind role (role_id) | site (site_id: a NARROWING of the role audience, it never grants
--    data), exactly the matching column (ck_report_share_kind). shared_by, shared_at; unshare = removed_at with removed_by
--    (ck_report_share_removed), once; a share line never changes otherwise (tg_report_share_guard, WW001 ck_report_share_final).
--    One live line per target, kind and role or site (ux_report_share_live). Every viewer's data is the viewer's own access
--    (D11, RS1): nothing here widens a row.
-- 5. app.kpi_alert_rule (RPT-04, D9, A5, spec 5.2; retained, retire only): a threshold alert on one KPI for one site or all the
--    owner's sites (site_id null: evaluated per site, one firing per site). name 2 to 80 unique among live rules ignoring case
--    (ux_kpi_alert_rule_name, 409 alert_rule_name_taken). comparison (entry RPT-04) below | above (a fixed threshold, required) |
--    below_target | above_target (the effective kpi_target is read at evaluation; no threshold stored)
--    (ck_kpi_alert_rule_threshold). period_kind day | week | month (the snapshot period the rule reads). cooldown_hours >= 1
--    (default 24; the bounds are rule data reporting.alert.cooldown_min_hours / cooldown_max_hours, checked by the service).
--    state active | paused | retired: paused exactly with a reason (ck_kpi_alert_rule_paused), retired exactly with when, who and
--    why (ck_kpi_alert_rule_retired). last_state ok | breached and last_fired_at (fire once per crossing, re-arm after one
--    evaluation back in range). tg_kpi_alert_rule_guard: a retirement is final (WW001 ck_kpi_alert_rule_retired_final).
--    kpi_definition_id, owner_user_id, created_at and created_by immutable (WW003).
-- 6. app.kpi_alert_recipient (spec 5.2; retained): the USERS of a rule (no address column exists). added_by, added_at; removed
--    with removed_at and removed_by (ck_kpi_alert_recipient_removed), once, and never changed otherwise
--    (tg_kpi_alert_recipient_guard, WW001 ck_kpi_alert_recipient_final). One live line per rule and user
--    (ux_kpi_alert_recipient_live). The recipient cap (reporting.alert.max_recipients) is rule data, checked by the service.
-- 7. app.kpi_alert_firing (spec 5.2; retained, APPEND-ONLY: ww_app SELECT and INSERT only, tg_reject_update stops every role,
--    WW001): one evaluation that fired (or was suppressed by the cooldown, suppressed_by_cooldown) for a rule, a scope (site_id;
--    null = the organization rollup) and a closed period, naming the current kpi_snapshot it read and the KPI definition version
--    in force; value and threshold_applied numeric(18,4) and the comparison as evaluated (a later rule edit never restates it);
--    notification_count and skipped_count (recipients without access at fire time; their ids ride in the audit payload, never
--    here). dedupe_key (kpi_alert:{rule}:{site}:{period}, entry RPT-04) is unique per organization (uq_kpi_alert_firing_dedupe):
--    a re-run of the job for the same rule, site and period inserts nothing (23505 = already fired).
-- 8. platform.import_template_target_kind_check (latest M066) gains kpi_targets (KPI targets, PLT-31) and report_budgets
--    (budget lines, RPT-27 / PLT-31): dropped and re-added under its own name with every earlier value kept (the M020 / M043 /
--    M066 pattern), NOT VALID and then validated. The template rows come from system-seed.json import_templates.
-- Not here, by design: the reporting.v_* dataset views of spec section 11 (the R2 catalog reports own constant SQL over the app
-- tables, K299; the R3 builder declares its per-dataset SQL the same way); notification types (platform.notification_type has
-- no code CHECK; seeded from system-seed.json).
-- Locks: seven new, empty tables; the import CHECK takes a brief ACCESS EXCLUSIVE lock on platform.import_template (a handful of
-- platform rows) and its VALIDATE scans that table once.

-- ---------------------------------------------------------------- 1. saved_report (RPT-02)
CREATE TABLE app.saved_report (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  owner_user_id uuid NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 80) NOT NULL,
  description text CHECK (description IS NULL OR char_length(btrim(description)) BETWEEN 1 AND 500),
  dataset_code text CHECK (dataset_code ~ '^[a-z][a-z0-9_.]{1,59}$') NOT NULL,
  base_report_code text CHECK (base_report_code IS NULL OR base_report_code ~ '^[A-Za-z][A-Za-z0-9_.-]{1,59}$'),
  spec jsonb CHECK (jsonb_typeof(spec) = 'object') NOT NULL,
  spec_version integer DEFAULT 1 CHECK (spec_version >= 1) NOT NULL,
  visibility text DEFAULT 'private' CHECK (visibility IN ('private','shared')) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.saved_report ADD CONSTRAINT pk_saved_report PRIMARY KEY (org_id, id);
-- a definition, never data: at most 20 KB of spec
ALTER TABLE app.saved_report ADD CONSTRAINT ck_saved_report_spec_size CHECK (octet_length(spec::text) <= 20480);
-- retired exactly with when, who and why
ALTER TABLE app.saved_report ADD CONSTRAINT ck_saved_report_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL)
  AND (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retired_reason IS NULL));
ALTER TABLE app.saved_report ADD CONSTRAINT fk_saved_report_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.saved_report ADD CONSTRAINT fk_saved_report_owner_user_id FOREIGN KEY (org_id, owner_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.saved_report ADD CONSTRAINT fk_saved_report_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the name is unique per owner among active reports, ignoring case and outer spaces (409 report_name_taken)
CREATE UNIQUE INDEX ux_saved_report_name ON app.saved_report (org_id, owner_user_id, lower(btrim(name))) WHERE state = 'active';
-- "Mine" (also the owner_user_id key's index)
CREATE INDEX ix_saved_report_owner ON app.saved_report (org_id, owner_user_id, state);
-- "Shared with me"
CREATE INDEX ix_saved_report_visibility ON app.saved_report (org_id, visibility, state);
CREATE INDEX ix_saved_report_dataset ON app.saved_report (org_id, dataset_code);
CREATE INDEX ix_saved_report_retired_by ON app.saved_report (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.saved_report ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.saved_report FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.saved_report AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.saved_report FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.saved_report TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.saved_report FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.saved_report FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.saved_report FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.saved_report FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'owner_user_id', 'created_at', 'created_by');

-- a retirement is final: a retired report never changes again (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_saved_report_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'retired' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Saved report % is retired; a retirement is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_saved_report_retired_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_saved_report_guard BEFORE UPDATE ON app.saved_report
  FOR EACH ROW EXECUTE FUNCTION app.tg_saved_report_guard();

-- ---------------------------------------------------------------- 2. dashboard (RPT-19, RPT-22, RPT-20)
CREATE TABLE app.dashboard (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kind text CHECK (kind IN ('role_default','custom','personal_copy','operations_leader')) NOT NULL,
  owner_user_id uuid,
  role_id uuid,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 80) NOT NULL,
  description text CHECK (description IS NULL OR char_length(btrim(description)) BETWEEN 1 AND 300),
  copied_from_id uuid,
  layout jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(layout) = 'object') NOT NULL,
  visibility text DEFAULT 'private' CHECK (visibility IN ('private','shared')) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.dashboard ADD CONSTRAINT pk_dashboard PRIMARY KEY (org_id, id);
-- an organization dashboard (role default, operations-leader page) has no owner; every other kind names its owner
ALTER TABLE app.dashboard ADD CONSTRAINT ck_dashboard_owner CHECK ((kind IN ('role_default','operations_leader')) = (owner_user_id IS NULL));
-- a role default names its role; no other kind does
ALTER TABLE app.dashboard ADD CONSTRAINT ck_dashboard_role CHECK ((kind = 'role_default') = (role_id IS NOT NULL));
-- a personal copy names the dashboard it came from; a custom dashboard may (Copy); the organization dashboards never do
ALTER TABLE app.dashboard ADD CONSTRAINT ck_dashboard_copied_from CHECK (
  (kind <> 'personal_copy' OR copied_from_id IS NOT NULL)
  AND (copied_from_id IS NULL OR (kind IN ('personal_copy','custom') AND copied_from_id <> id)));
-- the organization dashboards are shared by construction; a personal copy is never shared (422 copy_not_shareable first)
ALTER TABLE app.dashboard ADD CONSTRAINT ck_dashboard_visibility CHECK (
  (kind NOT IN ('role_default','operations_leader') OR visibility = 'shared')
  AND (kind <> 'personal_copy' OR visibility = 'private'));
-- the layout ({columns, order}) is at most 8 KB
ALTER TABLE app.dashboard ADD CONSTRAINT ck_dashboard_layout_size CHECK (octet_length(layout::text) <= 8192);
-- retired exactly with when, who and why
ALTER TABLE app.dashboard ADD CONSTRAINT ck_dashboard_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL)
  AND (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retired_reason IS NULL));
ALTER TABLE app.dashboard ADD CONSTRAINT fk_dashboard_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.dashboard ADD CONSTRAINT fk_dashboard_owner_user_id FOREIGN KEY (org_id, owner_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.dashboard ADD CONSTRAINT fk_dashboard_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.dashboard ADD CONSTRAINT fk_dashboard_copied_from_id FOREIGN KEY (org_id, copied_from_id) REFERENCES app.dashboard (org_id, id);
ALTER TABLE app.dashboard ADD CONSTRAINT fk_dashboard_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one active role default per role
CREATE UNIQUE INDEX ux_dashboard_role_default ON app.dashboard (org_id, role_id) WHERE kind = 'role_default' AND state = 'active';
-- one active operations-leader page per organization
CREATE UNIQUE INDEX ux_dashboard_ops_leader ON app.dashboard (org_id) WHERE kind = 'operations_leader' AND state = 'active';
-- the name is unique per owner among active dashboards (the organization dashboards share the null owner; 409 dashboard_name_taken)
CREATE UNIQUE INDEX ux_dashboard_owner_name ON app.dashboard (org_id,
  coalesce(owner_user_id, '00000000-0000-0000-0000-000000000000'::uuid), lower(btrim(name))) WHERE state = 'active';
-- "Mine" (also the owner_user_id key's index)
CREATE INDEX ix_dashboard_owner ON app.dashboard (org_id, owner_user_id, state) WHERE owner_user_id IS NOT NULL;
-- "Shared with me" and "Role defaults"
CREATE INDEX ix_dashboard_visibility ON app.dashboard (org_id, visibility, state);
CREATE INDEX ix_dashboard_role_id ON app.dashboard (org_id, role_id) WHERE role_id IS NOT NULL;
CREATE INDEX ix_dashboard_copied_from_id ON app.dashboard (org_id, copied_from_id) WHERE copied_from_id IS NOT NULL;
CREATE INDEX ix_dashboard_retired_by ON app.dashboard (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.dashboard ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.dashboard FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.dashboard AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.dashboard FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.dashboard TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.dashboard FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.dashboard FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.dashboard FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.dashboard FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kind', 'owner_user_id', 'role_id', 'copied_from_id', 'created_at', 'created_by');

-- a role default or the operations-leader page is never retired (409 dashboard_protected); a retirement is final (WW001,
-- labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_dashboard_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'retired' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Dashboard % is retired; a retirement is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_dashboard_retired_final';
  END IF;
  IF NEW.state = 'retired' AND OLD.kind IN ('role_default','operations_leader') THEN
    RAISE EXCEPTION 'Dashboard %: a role default or the operations-leader page is never retired', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_dashboard_protected';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_dashboard_guard BEFORE UPDATE ON app.dashboard
  FOR EACH ROW EXECUTE FUNCTION app.tg_dashboard_guard();

-- ---------------------------------------------------------------- 3. dashboard_tile
CREATE TABLE app.dashboard_tile (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  dashboard_id uuid NOT NULL,
  tile_kind text CHECK (tile_kind IN ('kpi','report','list','note')) NOT NULL,
  kpi_definition_id uuid,
  saved_report_id uuid,
  report_code text CHECK (report_code IS NULL OR report_code ~ '^[A-Za-z][A-Za-z0-9_.-]{1,59}$'),
  list_code text CHECK (list_code IS NULL OR list_code ~ '^[a-z][a-z0-9_.]{1,59}$'),
  note_text text CHECK (note_text IS NULL OR char_length(btrim(note_text)) BETWEEN 1 AND 200),
  options jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(options) = 'object') NOT NULL,
  position integer CHECK (position >= 0) NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.dashboard_tile ADD CONSTRAINT pk_dashboard_tile PRIMARY KEY (org_id, id);
-- exactly the reference of the kind: kpi = a KPI; report = a saved report OR a catalog report code; list = a list code; note = text
ALTER TABLE app.dashboard_tile ADD CONSTRAINT ck_tile_ref_matches_kind CHECK (
  (tile_kind = 'kpi' AND kpi_definition_id IS NOT NULL AND num_nonnulls(saved_report_id, report_code, list_code, note_text) = 0)
  OR (tile_kind = 'report' AND num_nonnulls(saved_report_id, report_code) = 1 AND num_nonnulls(kpi_definition_id, list_code, note_text) = 0)
  OR (tile_kind = 'list' AND list_code IS NOT NULL AND num_nonnulls(kpi_definition_id, saved_report_id, report_code, note_text) = 0)
  OR (tile_kind = 'note' AND note_text IS NOT NULL AND num_nonnulls(kpi_definition_id, saved_report_id, report_code, list_code) = 0));
-- the tile options (site, period, show_target, size) are at most 2 KB
ALTER TABLE app.dashboard_tile ADD CONSTRAINT ck_dashboard_tile_options_size CHECK (octet_length(options::text) <= 2048);
-- removed exactly with when and who
ALTER TABLE app.dashboard_tile ADD CONSTRAINT ck_dashboard_tile_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.dashboard_tile ADD CONSTRAINT fk_dashboard_tile_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.dashboard_tile ADD CONSTRAINT fk_dashboard_tile_dashboard_id FOREIGN KEY (org_id, dashboard_id) REFERENCES app.dashboard (org_id, id);
ALTER TABLE app.dashboard_tile ADD CONSTRAINT fk_dashboard_tile_kpi_definition_id FOREIGN KEY (org_id, kpi_definition_id) REFERENCES app.kpi_definition (org_id, id);
ALTER TABLE app.dashboard_tile ADD CONSTRAINT fk_dashboard_tile_saved_report_id FOREIGN KEY (org_id, saved_report_id) REFERENCES app.saved_report (org_id, id);
ALTER TABLE app.dashboard_tile ADD CONSTRAINT fk_dashboard_tile_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live tile per dashboard position (not deferrable: a reorder never writes a colliding position)
CREATE UNIQUE INDEX ux_dashboard_tile_position ON app.dashboard_tile (org_id, dashboard_id, position) WHERE removed_at IS NULL;
-- the tiles of a dashboard in order (also the dashboard_id key's index)
CREATE INDEX ix_dashboard_tile_dashboard ON app.dashboard_tile (org_id, dashboard_id, position);
CREATE INDEX ix_dashboard_tile_kpi_definition_id ON app.dashboard_tile (org_id, kpi_definition_id) WHERE kpi_definition_id IS NOT NULL;
-- "This report was retired": the tiles that point at a saved report
CREATE INDEX ix_dashboard_tile_saved_report_id ON app.dashboard_tile (org_id, saved_report_id) WHERE saved_report_id IS NOT NULL;
CREATE INDEX ix_dashboard_tile_removed_by ON app.dashboard_tile (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.dashboard_tile ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.dashboard_tile FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.dashboard_tile AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.dashboard_tile FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.dashboard_tile TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.dashboard_tile FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.dashboard_tile FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.dashboard_tile FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.dashboard_tile FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'dashboard_id', 'tile_kind', 'kpi_definition_id', 'saved_report_id', 'report_code', 'list_code', 'created_at', 'created_by');

-- removed, not deleted: a removed tile never changes again (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_dashboard_tile_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Dashboard tile % is removed; a removal is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_dashboard_tile_removed_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_dashboard_tile_guard BEFORE UPDATE ON app.dashboard_tile
  FOR EACH ROW EXECUTE FUNCTION app.tg_dashboard_tile_guard();

-- ---------------------------------------------------------------- 4. report_share (RPT-02, RPT-22)
CREATE TABLE app.report_share (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  saved_report_id uuid,
  dashboard_id uuid,
  share_kind text CHECK (share_kind IN ('role','site')) NOT NULL,
  role_id uuid,
  site_id uuid,
  shared_by uuid NOT NULL,
  shared_at timestamptz DEFAULT now() NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.report_share ADD CONSTRAINT pk_report_share PRIMARY KEY (org_id, id);
-- a share line belongs to exactly one saved report or one dashboard
ALTER TABLE app.report_share ADD CONSTRAINT ck_report_share_one_target CHECK (num_nonnulls(saved_report_id, dashboard_id) = 1);
-- a role line names its role; a site line (a narrowing of the audience, never a grant of data) names its site
ALTER TABLE app.report_share ADD CONSTRAINT ck_report_share_kind CHECK (
  (share_kind = 'role' AND role_id IS NOT NULL AND site_id IS NULL)
  OR (share_kind = 'site' AND site_id IS NOT NULL AND role_id IS NULL));
-- unshared exactly with when and who
ALTER TABLE app.report_share ADD CONSTRAINT ck_report_share_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_saved_report_id FOREIGN KEY (org_id, saved_report_id) REFERENCES app.saved_report (org_id, id);
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_dashboard_id FOREIGN KEY (org_id, dashboard_id) REFERENCES app.dashboard (org_id, id);
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_shared_by FOREIGN KEY (org_id, shared_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_share ADD CONSTRAINT fk_report_share_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live line per target, kind and role or site
CREATE UNIQUE INDEX ux_report_share_live ON app.report_share (org_id,
  coalesce(saved_report_id, '00000000-0000-0000-0000-000000000000'::uuid),
  coalesce(dashboard_id, '00000000-0000-0000-0000-000000000000'::uuid), share_kind,
  coalesce(role_id, '00000000-0000-0000-0000-000000000000'::uuid),
  coalesce(site_id, '00000000-0000-0000-0000-000000000000'::uuid)) WHERE removed_at IS NULL;
CREATE INDEX ix_report_share_saved_report_id ON app.report_share (org_id, saved_report_id) WHERE saved_report_id IS NOT NULL;
CREATE INDEX ix_report_share_dashboard_id ON app.report_share (org_id, dashboard_id) WHERE dashboard_id IS NOT NULL;
-- "Shared with me": the live lines of the caller's roles (also the role_id key's index)
CREATE INDEX ix_report_share_role_id ON app.report_share (org_id, role_id) WHERE role_id IS NOT NULL;
CREATE INDEX ix_report_share_site_id ON app.report_share (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_report_share_shared_by ON app.report_share (org_id, shared_by);
CREATE INDEX ix_report_share_removed_by ON app.report_share (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.report_share ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_share FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_share AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_share FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.report_share TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.report_share FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_share FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_share FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_share FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'saved_report_id', 'dashboard_id', 'share_kind', 'role_id', 'site_id', 'shared_by', 'shared_at', 'created_at', 'created_by');

-- a share line is never edited: only the unshare is written, once (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_report_share_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','removed_at','removed_by'];
BEGIN
  IF (OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
        IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']))
     OR (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'Share line %: a share is never edited; it is removed once', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_share_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_report_share_guard BEFORE UPDATE ON app.report_share
  FOR EACH ROW EXECUTE FUNCTION app.tg_report_share_guard();

-- ---------------------------------------------------------------- 5. kpi_alert_rule (RPT-04, D9, A5)
CREATE TABLE app.kpi_alert_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kpi_definition_id uuid NOT NULL,
  site_id uuid,
  name text CHECK (char_length(btrim(name)) BETWEEN 2 AND 80) NOT NULL,
  comparison text CHECK (comparison IN ('below','above','below_target','above_target')) NOT NULL,
  threshold numeric(18,4),
  period_kind text DEFAULT 'day' CHECK (period_kind IN ('day','week','month')) NOT NULL,
  cooldown_hours integer DEFAULT 24 CHECK (cooldown_hours >= 1) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','paused','retired')) NOT NULL,
  last_state text DEFAULT 'ok' CHECK (last_state IN ('ok','breached')) NOT NULL,
  last_fired_at timestamptz,
  paused_reason text CHECK (paused_reason IS NULL OR char_length(btrim(paused_reason)) BETWEEN 3 AND 500),
  owner_user_id uuid NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT pk_kpi_alert_rule PRIMARY KEY (org_id, id);
-- a fixed comparison carries its threshold (422 alert_threshold_required); a target comparison stores none
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT ck_kpi_alert_rule_threshold CHECK ((comparison IN ('below','above')) = (threshold IS NOT NULL));
-- paused exactly with a reason
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT ck_kpi_alert_rule_paused CHECK ((state = 'paused') = (paused_reason IS NOT NULL));
-- retired exactly with when, who and why
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT ck_kpi_alert_rule_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL)
  AND (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retired_reason IS NULL));
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT fk_kpi_alert_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT fk_kpi_alert_rule_kpi_definition_id FOREIGN KEY (org_id, kpi_definition_id) REFERENCES app.kpi_definition (org_id, id);
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT fk_kpi_alert_rule_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT fk_kpi_alert_rule_owner_user_id FOREIGN KEY (org_id, owner_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.kpi_alert_rule ADD CONSTRAINT fk_kpi_alert_rule_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the name is unique among live rules, ignoring case and outer spaces (409 alert_rule_name_taken)
CREATE UNIQUE INDEX ux_kpi_alert_rule_name ON app.kpi_alert_rule (org_id, lower(btrim(name))) WHERE state <> 'retired';
-- the snapshot job's read: the active rules of a KPI
CREATE INDEX ix_kpi_alert_rule_eval ON app.kpi_alert_rule (org_id, state, kpi_definition_id);
CREATE INDEX ix_kpi_alert_rule_kpi_definition_id ON app.kpi_alert_rule (org_id, kpi_definition_id);
CREATE INDEX ix_kpi_alert_rule_site_id ON app.kpi_alert_rule (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_kpi_alert_rule_owner_user_id ON app.kpi_alert_rule (org_id, owner_user_id);
CREATE INDEX ix_kpi_alert_rule_retired_by ON app.kpi_alert_rule (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.kpi_alert_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_alert_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_alert_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_alert_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.kpi_alert_rule TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.kpi_alert_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_alert_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_alert_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.kpi_alert_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kpi_definition_id', 'owner_user_id', 'created_at', 'created_by');

-- a retirement is final: a retired rule never changes again (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_kpi_alert_rule_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'retired' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Alert rule % is retired; a retirement is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_alert_rule_retired_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_kpi_alert_rule_guard BEFORE UPDATE ON app.kpi_alert_rule
  FOR EACH ROW EXECUTE FUNCTION app.tg_kpi_alert_rule_guard();

-- ---------------------------------------------------------------- 6. kpi_alert_recipient
CREATE TABLE app.kpi_alert_recipient (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  alert_rule_id uuid NOT NULL,
  user_id uuid NOT NULL,
  added_by uuid NOT NULL,
  added_at timestamptz DEFAULT now() NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT pk_kpi_alert_recipient PRIMARY KEY (org_id, id);
-- removed exactly with when and who
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT ck_kpi_alert_recipient_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT fk_kpi_alert_recipient_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT fk_kpi_alert_recipient_alert_rule_id FOREIGN KEY (org_id, alert_rule_id) REFERENCES app.kpi_alert_rule (org_id, id);
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT fk_kpi_alert_recipient_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT fk_kpi_alert_recipient_added_by FOREIGN KEY (org_id, added_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.kpi_alert_recipient ADD CONSTRAINT fk_kpi_alert_recipient_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live line per rule and user
CREATE UNIQUE INDEX ux_kpi_alert_recipient_live ON app.kpi_alert_recipient (org_id, alert_rule_id, user_id) WHERE removed_at IS NULL;
CREATE INDEX ix_kpi_alert_recipient_alert_rule_id ON app.kpi_alert_recipient (org_id, alert_rule_id);
CREATE INDEX ix_kpi_alert_recipient_user_id ON app.kpi_alert_recipient (org_id, user_id);
CREATE INDEX ix_kpi_alert_recipient_added_by ON app.kpi_alert_recipient (org_id, added_by);
CREATE INDEX ix_kpi_alert_recipient_removed_by ON app.kpi_alert_recipient (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.kpi_alert_recipient ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_alert_recipient FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_alert_recipient AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_alert_recipient FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.kpi_alert_recipient TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.kpi_alert_recipient FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_alert_recipient FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_alert_recipient FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.kpi_alert_recipient FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'alert_rule_id', 'user_id', 'added_by', 'added_at', 'created_at', 'created_by');

-- a recipient line is never edited: only the removal is written, once (WW001, labelled). Fires after tg_immutable_keys.
CREATE FUNCTION app.tg_kpi_alert_recipient_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','removed_at','removed_by'];
BEGIN
  IF (OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
        IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']))
     OR (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'Alert recipient %: a recipient line is never edited; it is removed once', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_alert_recipient_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_kpi_alert_recipient_guard BEFORE UPDATE ON app.kpi_alert_recipient
  FOR EACH ROW EXECUTE FUNCTION app.tg_kpi_alert_recipient_guard();

-- ---------------------------------------------------------------- 7. kpi_alert_firing (append-only)
CREATE TABLE app.kpi_alert_firing (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  alert_rule_id uuid NOT NULL,
  kpi_snapshot_id uuid NOT NULL,
  kpi_definition_version_id uuid NOT NULL,
  site_id uuid,
  period_kind text CHECK (period_kind IN ('day','week','month')) NOT NULL,
  period_start date NOT NULL,
  period_end date NOT NULL,
  comparison text CHECK (comparison IN ('below','above','below_target','above_target')) NOT NULL,
  value numeric(18,4) NOT NULL,
  threshold_applied numeric(18,4) NOT NULL,
  dedupe_key text CHECK (char_length(dedupe_key) BETWEEN 1 AND 200) NOT NULL,
  fired_at timestamptz DEFAULT now() NOT NULL,
  notification_count integer DEFAULT 0 CHECK (notification_count >= 0) NOT NULL,
  skipped_count integer DEFAULT 0 CHECK (skipped_count >= 0) NOT NULL,
  suppressed_by_cooldown boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT pk_kpi_alert_firing PRIMARY KEY (org_id, id);
-- a re-run of the job for the same rule, site and period fires nothing twice (23505 = already fired)
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT uq_kpi_alert_firing_dedupe UNIQUE (org_id, dedupe_key);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT ck_kpi_alert_firing_period CHECK (period_end >= period_start);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT fk_kpi_alert_firing_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT fk_kpi_alert_firing_alert_rule_id FOREIGN KEY (org_id, alert_rule_id) REFERENCES app.kpi_alert_rule (org_id, id);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT fk_kpi_alert_firing_kpi_snapshot_id FOREIGN KEY (org_id, kpi_snapshot_id) REFERENCES app.kpi_snapshot (org_id, id);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT fk_kpi_alert_firing_kpi_definition_version_id FOREIGN KEY (org_id, kpi_definition_version_id) REFERENCES app.kpi_definition_version (org_id, id);
ALTER TABLE app.kpi_alert_firing ADD CONSTRAINT fk_kpi_alert_firing_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
-- the History tab of a rule, newest first (also the alert_rule_id key's index)
CREATE INDEX ix_kpi_alert_firing_rule ON app.kpi_alert_firing (org_id, alert_rule_id, fired_at DESC);
CREATE INDEX ix_kpi_alert_firing_kpi_snapshot_id ON app.kpi_alert_firing (org_id, kpi_snapshot_id);
CREATE INDEX ix_kpi_alert_firing_kpi_definition_version_id ON app.kpi_alert_firing (org_id, kpi_definition_version_id);
CREATE INDEX ix_kpi_alert_firing_site_id ON app.kpi_alert_firing (org_id, site_id) WHERE site_id IS NOT NULL;
ALTER TABLE app.kpi_alert_firing ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_alert_firing FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_alert_firing AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_alert_firing FROM PUBLIC;
GRANT SELECT, INSERT ON app.kpi_alert_firing TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.kpi_alert_firing FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_alert_firing FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_alert_firing FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 8. import template kinds (PLT-31, RPT-27)
ALTER TABLE platform.import_template DROP CONSTRAINT import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy','work_orders',
  'parts','stock_levels','vendors',
  'kpi_targets','report_budgets')) NOT VALID;
ALTER TABLE platform.import_template VALIDATE CONSTRAINT import_template_target_kind_check;
