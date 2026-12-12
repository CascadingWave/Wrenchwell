-- M255 (Run 14 round R7, imported refrigerant history; Functional Spec Refrigerant R7 sections 2.1 (M280), 3.1, 4.1, 4.2 and 10; REF-69;
-- Addendum RR11, RR26, RC16; ruling F1468). The spec's proposed number M280 is taken as M255 (RC16, the R7 range M255 to M260 of this
-- builder). Additive or relaxing only: M001-M130 and M200-M254 are not edited.
-- 1. platform.import_template_target_kind_check (latest M079) gains refrigerant_history (RELAXING, disclosed): dropped and re-added under
--    its own name with every earlier value kept (the M020 / M043 / M066 / M071 / M079 pattern), NOT VALID and then validated. The template
--    row (refrigerant_history v1) comes from system-seed.json import_templates.
-- 2. app.imported_history_row: the staging of imported refrigerant history. NOT a pack record and NOT a refrigerant_transaction: a committed
--    import writes pending rows only (no transaction, no calculation run, no clock, no exceedance, no notice). A person holding
--    refrigerant.accept_history accepts or rejects a row (person-only, RR26; F1468: the importer cannot accept their own batch, a SECOND
--    person accepts); an accepted row becomes one leak-rate calculation run of the accepting person (input imported true) and one
--    recompute request of the appliance series (PEN-09), recorded on the row (calc_run_id, recompute_request_id).
--    Integrity: every column but the decision columns is immutable (tg_imported_history_row_immutable, WW003); a decision is final
--    (tg_imported_history_row_decide_once: a row that left pending never changes its decision, WW003; decided_at is the DATABASE clock,
--    set by the trigger whatever the client sent; calc_run_id and recompute_request_id are written once); no row is ever deleted
--    (tg_reject_delete, owner too; tg_reject_truncate); ww_app holds SELECT, INSERT and a column-limited UPDATE, never DELETE.
--    CHECKs: state list; ck_imported_history_row_decision (pending has no decision; accepted and rejected have decided_by and decided_at;
--    rejected has its reason); quantity positive with scale 4 (exact pounds, never a float); text bounds; row_hash a SHA-256 hex.
--    Unique (org_id, appliance_asset_id, row_hash): the same line in a second file is a duplicate (refused by the dry run; this is the
--    floor); unique (org_id, batch_id, row_no).
--    Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id.
--    Retention: record type refrigerant_imported_history (system-seed.json), module refrigerant, follows asset through appliance_asset_id,
--    purge false (RS retention: the product never deletes a staged row).
-- Locks: platform.import_template is small (one CHECK dropped and re-added NOT VALID, then validated); one new, empty table.

-- ---------------------------------------------------------------- 1. import template kind (relaxing)
ALTER TABLE platform.import_template DROP CONSTRAINT import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy','work_orders',
  'parts','stock_levels','vendors',
  'kpi_targets','report_budgets',
  'users',
  'refrigerant_history')) NOT VALID;
ALTER TABLE platform.import_template VALIDATE CONSTRAINT import_template_target_kind_check;

-- ---------------------------------------------------------------- 2. app.imported_history_row
CREATE TABLE app.imported_history_row (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  batch_id uuid NOT NULL,
  row_no integer CHECK (row_no >= 1) NOT NULL,
  site_id uuid NOT NULL,
  appliance_asset_id uuid NOT NULL,
  occurred_on date NOT NULL,
  occurred_at timestamptz,
  quantity_lb numeric(14,4) CHECK (quantity_lb > 0) NOT NULL,
  refrigerant_type text CHECK (char_length(refrigerant_type) BETWEEN 1 AND 100) NOT NULL,
  reason_code text CHECK (char_length(reason_code) BETWEEN 1 AND 100) NOT NULL,
  cylinder_ref text CHECK (cylinder_ref IS NULL OR char_length(cylinder_ref) BETWEEN 1 AND 200),
  source_note text CHECK (source_note IS NULL OR char_length(source_note) BETWEEN 1 AND 500),
  actor_kind text DEFAULT 'import' CHECK (actor_kind IN ('import')) NOT NULL,
  imported_by uuid NOT NULL,
  imported_at timestamptz DEFAULT clock_timestamp() NOT NULL,
  state text DEFAULT 'pending' CHECK (state IN ('pending','accepted','rejected')) NOT NULL,
  decided_by uuid,
  decided_at timestamptz,
  decision_reason text CHECK (decision_reason IS NULL OR char_length(btrim(decision_reason)) BETWEEN 1 AND 1000),
  calc_run_id uuid,
  recompute_request_id uuid,
  row_hash text CHECK (row_hash ~ '^[0-9a-f]{64}$') NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.imported_history_row ADD CONSTRAINT pk_imported_history_row PRIMARY KEY (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT ck_imported_history_row_decision CHECK (
  (state = 'pending' AND decided_by IS NULL AND decided_at IS NULL AND decision_reason IS NULL)
  OR (state = 'accepted' AND decided_by IS NOT NULL AND decided_at IS NOT NULL)
  OR (state = 'rejected' AND decided_by IS NOT NULL AND decided_at IS NOT NULL AND char_length(btrim(coalesce(decision_reason, ''))) BETWEEN 3 AND 1000));
ALTER TABLE app.imported_history_row ADD CONSTRAINT ck_imported_history_row_run CHECK (state = 'accepted' OR (calc_run_id IS NULL AND recompute_request_id IS NULL));
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_batch_id FOREIGN KEY (org_id, batch_id) REFERENCES app.import_batch (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_appliance_asset_id FOREIGN KEY (org_id, appliance_asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_imported_by FOREIGN KEY (org_id, imported_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_calc_run_id FOREIGN KEY (org_id, calc_run_id) REFERENCES app.calc_run (org_id, id);
ALTER TABLE app.imported_history_row ADD CONSTRAINT fk_imported_history_row_recompute_request_id FOREIGN KEY (org_id, recompute_request_id) REFERENCES app.calc_recompute_request (org_id, id);
CREATE UNIQUE INDEX ux_imported_history_row_hash ON app.imported_history_row (org_id, appliance_asset_id, row_hash);
CREATE UNIQUE INDEX ux_imported_history_row_batch_row ON app.imported_history_row (org_id, batch_id, row_no);
CREATE INDEX ix_imported_history_row_batch_state ON app.imported_history_row (org_id, batch_id, state);
CREATE INDEX ix_imported_history_row_appliance_state ON app.imported_history_row (org_id, appliance_asset_id, state, occurred_on);
CREATE INDEX ix_imported_history_row_site_id ON app.imported_history_row (org_id, site_id);
CREATE INDEX ix_imported_history_row_imported_by ON app.imported_history_row (org_id, imported_by);
CREATE INDEX ix_imported_history_row_decided_by ON app.imported_history_row (org_id, decided_by) WHERE decided_by IS NOT NULL;
CREATE INDEX ix_imported_history_row_calc_run_id ON app.imported_history_row (org_id, calc_run_id) WHERE calc_run_id IS NOT NULL;
CREATE INDEX ix_imported_history_row_recompute_request_id ON app.imported_history_row (org_id, recompute_request_id) WHERE recompute_request_id IS NOT NULL;
ALTER TABLE app.imported_history_row ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.imported_history_row FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.imported_history_row AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.imported_history_row FROM PUBLIC;
GRANT SELECT, INSERT ON app.imported_history_row TO ww_app;
GRANT UPDATE (state, decided_by, decided_at, decision_reason, calc_run_id, recompute_request_id, updated_at, updated_by, row_version) ON app.imported_history_row TO ww_app; -- the decision columns only; no DELETE

-- the staged content is written once
CREATE TRIGGER tg_imported_history_row_immutable BEFORE UPDATE ON app.imported_history_row FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable(
  'id', 'org_id', 'batch_id', 'row_no', 'site_id', 'appliance_asset_id', 'occurred_on', 'occurred_at', 'quantity_lb', 'refrigerant_type', 'reason_code', 'cylinder_ref',
  'source_note', 'actor_kind', 'imported_by', 'imported_at', 'row_hash', 'created_at', 'created_by');

-- a decision is final and stamped with the database clock; the run and the request of an acceptance are written once
CREATE FUNCTION app.tg_imported_history_row_decide_once() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state <> 'pending' AND (NEW.state IS DISTINCT FROM OLD.state OR NEW.decided_by IS DISTINCT FROM OLD.decided_by
                                 OR NEW.decided_at IS DISTINCT FROM OLD.decided_at OR NEW.decision_reason IS DISTINCT FROM OLD.decision_reason) THEN
    RAISE EXCEPTION 'imported history row % was already decided', OLD.id USING ERRCODE = 'WW003';
  END IF;
  IF (OLD.calc_run_id IS NOT NULL AND NEW.calc_run_id IS DISTINCT FROM OLD.calc_run_id)
     OR (OLD.recompute_request_id IS NOT NULL AND NEW.recompute_request_id IS DISTINCT FROM OLD.recompute_request_id) THEN
    RAISE EXCEPTION 'imported history row %: the run of its acceptance is written once', OLD.id USING ERRCODE = 'WW003';
  END IF;
  IF OLD.state = 'pending' AND NEW.state <> 'pending' THEN
    NEW.decided_at := clock_timestamp();
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_imported_history_row_decide_once BEFORE UPDATE ON app.imported_history_row FOR EACH ROW EXECUTE FUNCTION app.tg_imported_history_row_decide_once();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.imported_history_row FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.imported_history_row FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
