-- M229 (Run 14 round R2, the refrigerant cylinder register; Functional Spec Refrigerant R2 sections 2.4 and 3.4; REF-15; Addendum RR5, RC11,
-- RC16; ruling F1348). The spec's proposed number M234 is taken as M229 (RC16). Additive only.
-- app.refrigerant_cylinder: one cylinder (ID or lot) of one refrigerant type at its home site. Mutable register row: ww_app may UPDATE only
-- condition, size_lb, tare_lb, bin_id, status, the retired_* columns, notes and the update audit columns (column-level grant); cylinder_code,
-- refrigerant_type, container_class, site_id and created_* are immutable (tg_immutable_keys, WW003); row_version moves by one on every update
-- (tg_bump_row_version, 40001 on a stale version). Never deleted (no DELETE grant, tg_reject_delete WW002, tg_reject_truncate).
-- Lifecycle (tg_refrigerant_cylinder_rules, WW003 ck_refrigerant_cylinder_lifecycle): inserted active; active -> retired only; a retired
-- cylinder is frozen (no column changes, so its balance history is final). retired_at, retired_by and retired_reason (10 to 500) are set
-- exactly when retired (ck_refrigerant_cylinder_retired). A retired cylinder takes no new transaction or event (the service's 409
-- cylinder_retired; M230's check trigger refuses an event on it too).
-- Quantities (CG6): exact numeric(18,4) pounds, no float. size_lb is the nominal capacity (> 0); tare_lb >= 0 when known.
-- The code is unique per organization, case-insensitive (ux_refrigerant_cylinder_code); refrigerant_type is a code of the attribute choice
-- list (F1321: ref_refrigerant_type plus other), 1 to 60 characters as on the transaction. bin_id is an optional link to a stock bin
-- (app.stock_location); no stock posting is made from here.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK (the client may send the id), FORCE RLS ww_tenant_isolation, standard audit columns,
-- an index on every FK. Retention: record type refrigerant_cylinder (system-seed.json), module refrigerant, event retired, purge false,
-- regulated (F1348); periods are REF-64 (R6).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.refrigerant_cylinder (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  cylinder_code text CHECK (char_length(btrim(cylinder_code)) BETWEEN 1 AND 60 AND char_length(cylinder_code) <= 60) NOT NULL,
  refrigerant_type text CHECK (char_length(refrigerant_type) <= 60 AND char_length(btrim(refrigerant_type)) >= 1) NOT NULL,
  condition text CHECK (condition IN ('virgin_purchased','recovered','reclaimed')) NOT NULL,
  container_class text CHECK (container_class IN ('disposable','refillable')) NOT NULL,
  size_lb numeric(18,4) CHECK (size_lb > 0) NOT NULL,
  tare_lb numeric(18,4) CHECK (tare_lb IS NULL OR tare_lb >= 0),
  bin_id uuid,
  status text DEFAULT 'active' CHECK (status IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text,
  notes text CHECK (notes IS NULL OR (char_length(btrim(notes)) BETWEEN 1 AND 1000 AND char_length(notes) <= 1000)),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.refrigerant_cylinder ADD CONSTRAINT pk_refrigerant_cylinder PRIMARY KEY (org_id, id);
-- the retirement columns are set together, exactly when retired; the reason is 10 to 500 characters
ALTER TABLE app.refrigerant_cylinder ADD CONSTRAINT ck_refrigerant_cylinder_retired CHECK (
  (status = 'retired') = (retired_at IS NOT NULL)
  AND (status = 'retired') = (retired_by IS NOT NULL)
  AND (status = 'retired') = (retired_reason IS NOT NULL)
  AND (retired_reason IS NULL OR (char_length(btrim(retired_reason)) BETWEEN 10 AND 500 AND char_length(retired_reason) <= 500)));
ALTER TABLE app.refrigerant_cylinder ADD CONSTRAINT fk_refrigerant_cylinder_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.refrigerant_cylinder ADD CONSTRAINT fk_refrigerant_cylinder_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.refrigerant_cylinder ADD CONSTRAINT fk_refrigerant_cylinder_bin_id FOREIGN KEY (org_id, bin_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.refrigerant_cylinder ADD CONSTRAINT fk_refrigerant_cylinder_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one code per organization, case-insensitive (409 cylinder_code_exists)
CREATE UNIQUE INDEX ux_refrigerant_cylinder_code ON app.refrigerant_cylinder (org_id, lower(cylinder_code));
-- the site's register by status (also the site key's index)
CREATE INDEX ix_refrigerant_cylinder_site_status ON app.refrigerant_cylinder (org_id, site_id, status);
CREATE INDEX ix_refrigerant_cylinder_bin_id ON app.refrigerant_cylinder (org_id, bin_id) WHERE bin_id IS NOT NULL;
CREATE INDEX ix_refrigerant_cylinder_retired_by ON app.refrigerant_cylinder (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.refrigerant_cylinder ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.refrigerant_cylinder FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.refrigerant_cylinder AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.refrigerant_cylinder FROM PUBLIC;
GRANT SELECT, INSERT ON app.refrigerant_cylinder TO ww_app; -- no DELETE for the app role
GRANT UPDATE (condition, size_lb, tare_lb, bin_id, status, retired_at, retired_by, retired_reason, notes, updated_at, updated_by, row_version)
  ON app.refrigerant_cylinder TO ww_app;

-- inserted active; active -> retired only; a retired cylinder is frozen (WW003)
CREATE FUNCTION app.tg_refrigerant_cylinder_rules() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.status <> 'active' THEN
      RAISE EXCEPTION 'refrigerant cylinder %: a cylinder is registered active', NEW.id
        USING ERRCODE = 'WW003', CONSTRAINT = 'ck_refrigerant_cylinder_lifecycle';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.status = 'retired' THEN
    RAISE EXCEPTION 'refrigerant cylinder %: a retired cylinder is not changed', OLD.id
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_refrigerant_cylinder_lifecycle';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_refrigerant_cylinder_rules BEFORE INSERT OR UPDATE ON app.refrigerant_cylinder FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_cylinder_rules();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.refrigerant_cylinder FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.refrigerant_cylinder FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'cylinder_code', 'refrigerant_type', 'container_class', 'site_id', 'created_at', 'created_by');
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.refrigerant_cylinder FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.refrigerant_cylinder FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
