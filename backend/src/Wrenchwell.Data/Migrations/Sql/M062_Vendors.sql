-- M062 (Run 5 round R3, vendors: INV-22, INV-20, INV-23; Functional Spec Purchasing sections 4 and 5; Run 5 Architecture
-- Addendum D14, D15, A5, A8; R3 build contract section 1). Additive only; M001-M061 are not edited. Nothing is deleted and no
-- existing value is rewritten (no UPDATE in this migration).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate, the common
-- audit columns, an index on every foreign key; mutable tables carry row_version with tg_bump_row_version and
-- tg_immutable_keys. All amounts are exact decimals: numeric(18,4) quantities, numeric(14,4) unit USD.
-- 1. app.vendor (D14): name 2 to 120; name_key generated (lower case, trimmed, inner spaces collapsed) unique among ACTIVE
--    vendors (ux_vendor_name_live, 23505 -> vendor_name_exists); status active | inactive; an inactive vendor names who,
--    when and why, and an active one names none of them (ck_vendor_deactivated: reactivation clears all three);
--    payment_terms, tax_id, notes optional. Mutable (no final state: reactivate is allowed).
-- 2. app.vendor_contact: a person at a vendor; email lower case with one "@" (ck_vendor_contact_email); one live primary
--    contact per vendor (ux_vendor_contact_primary: clear the old primary before setting the new one in the same
--    transaction); removed (soft) with who and when; a removed contact is final (WW001). vendor_id immutable.
-- 3. app.vendor_insurance_certificate (D15): the stored file of a certificate, insurer, policy number, effective and expiry
--    dates (expiry required, never before the effective date); superseded (who and when together) and nothing else may
--    change; a supersede is never undone (WW001, ck_vendor_insurance_certificate_frozen). vendor_id and file_object_id
--    immutable. The expiry sweep reads ix_vendor_insurance_certificate_expiry.
-- 4. app.part_vendor (D14, F-20): the link of a part to a vendor with lead time 0 to 730 days, minimum order quantity and order
--    multiple (> 0) and the purchase unit; one ACTIVE link per part and vendor (ux_part_vendor_live) and one preferred ACTIVE
--    link per part (ux_part_vendor_preferred: clear the old preferred before setting the new one in the same transaction).
--    A removed link is inactive with who and when (ck_part_vendor_removed), never preferred (ck_part_vendor_preferred_active)
--    and final (WW001; a re-link is a new row). part_id and vendor_id immutable.
-- 5. app.part_price (D14, APPEND-ONLY): the price history of a part at a vendor: unit price >= 0 per purchase unit (null =
--    base unit), effective date, source receipt | manual | import; a receipt price names its receipt line, the others do not
--    (ck_part_price_source), at most one price per receipt line (ux_part_price_receipt_line). The key to po_receipt_line is
--    added in M063 (the table is created there). ww_app SELECT and INSERT only; platform.tg_reject_update (WW001),
--    tg_reject_delete, tg_reject_truncate. recorded_by carries no user key on purpose (an import may record as the system
--    actor, like stock_transaction.actor_user_id).
-- 6. app.part_supplier_number.vendor_id (M059 column, A8): the vendor key fk_part_supplier_number_vendor_id, added NOT VALID
--    and then validated (every vendor_id is null today; ix_part_supplier_number_vendor_id exists since M059).
-- 7. app.reminder_log.item_type (M048): the CHECK (default name reminder_log_item_type_check) is re-added with
--    'vendor_insurance_certificate' for the insurance expiry reminder of the one reminder service (PMS-22), NOT VALID then
--    validated. reminder_log.site_id stays NOT NULL: the reminder service names a site for a vendor-wide item.
-- Not here, by design: notification types and rule data (system-seed.json); the attached_to_type of the certificate file
-- (app.file_object.attached_to_type has no value CHECK, M003); no permission verb or numbering kind is new.
-- Locks: part_supplier_number (Run 5 table, small) and reminder_log (small) are scanned once each to validate (SHARE UPDATE
-- EXCLUSIVE, writes continue); DROP / ADD CONSTRAINT on reminder_log takes a brief ACCESS EXCLUSIVE lock. Every other object
-- is a new, empty table.

-- ---------------------------------------------------------------- 1. vendor (D14)
CREATE TABLE app.vendor (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 2 AND 120) NOT NULL,
  name_key text GENERATED ALWAYS AS (lower(regexp_replace(btrim(name), '[[:space:]]+', ' ', 'g'))) STORED NOT NULL,
  status text DEFAULT 'active' CHECK (status IN ('active','inactive')) NOT NULL,
  payment_terms text CHECK (payment_terms IS NULL OR char_length(btrim(payment_terms)) BETWEEN 1 AND 120),
  tax_id text CHECK (tax_id IS NULL OR char_length(btrim(tax_id)) BETWEEN 1 AND 40),
  notes text CHECK (notes IS NULL OR char_length(btrim(notes)) BETWEEN 1 AND 2000),
  deactivated_at timestamptz,
  deactivated_by uuid,
  deactivated_reason text CHECK (deactivated_reason IS NULL OR char_length(btrim(deactivated_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.vendor ADD CONSTRAINT pk_vendor PRIMARY KEY (org_id, id);
-- inactive exactly with who, when and why (422 reason_required)
ALTER TABLE app.vendor ADD CONSTRAINT ck_vendor_deactivated CHECK (
  (status = 'inactive') = (deactivated_at IS NOT NULL)
  AND (deactivated_at IS NULL) = (deactivated_by IS NULL)
  AND (deactivated_at IS NULL) = (deactivated_reason IS NULL));
ALTER TABLE app.vendor ADD CONSTRAINT fk_vendor_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.vendor ADD CONSTRAINT fk_vendor_deactivated_by FOREIGN KEY (org_id, deactivated_by) REFERENCES app.app_user (org_id, id);
-- one active vendor per name ignoring case and spacing (422 vendor_name_exists)
CREATE UNIQUE INDEX ux_vendor_name_live ON app.vendor (org_id, name_key) WHERE status = 'active';
-- the list (status filter, name order and prefix search)
CREATE INDEX ix_vendor_name_key ON app.vendor (org_id, status, name_key text_pattern_ops);
CREATE INDEX ix_vendor_deactivated_by ON app.vendor (org_id, deactivated_by) WHERE deactivated_by IS NOT NULL;
ALTER TABLE app.vendor ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.vendor FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.vendor AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.vendor FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.vendor TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.vendor FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.vendor FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.vendor FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.vendor FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. vendor_contact
CREATE TABLE app.vendor_contact (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  vendor_id uuid NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 120) NOT NULL,
  role text CHECK (role IS NULL OR char_length(btrim(role)) BETWEEN 1 AND 60),
  email text,
  phone text CHECK (phone IS NULL OR char_length(btrim(phone)) BETWEEN 1 AND 40),
  is_primary boolean DEFAULT false NOT NULL,
  notes text CHECK (notes IS NULL OR char_length(btrim(notes)) BETWEEN 1 AND 500),
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.vendor_contact ADD CONSTRAINT pk_vendor_contact PRIMARY KEY (org_id, id);
-- stored lower case, at most 254 characters, one "@" with text on both sides (422 email_invalid)
ALTER TABLE app.vendor_contact ADD CONSTRAINT ck_vendor_contact_email CHECK (
  email IS NULL OR (char_length(email) BETWEEN 3 AND 254 AND email = lower(email) AND email ~ '^[^@[:space:]]+@[^@[:space:]]+$'));
ALTER TABLE app.vendor_contact ADD CONSTRAINT ck_vendor_contact_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.vendor_contact ADD CONSTRAINT fk_vendor_contact_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.vendor_contact ADD CONSTRAINT fk_vendor_contact_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.vendor_contact ADD CONSTRAINT fk_vendor_contact_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live primary contact per vendor
CREATE UNIQUE INDEX ux_vendor_contact_primary ON app.vendor_contact (org_id, vendor_id) WHERE is_primary AND removed_at IS NULL;
CREATE INDEX ix_vendor_contact_vendor_id ON app.vendor_contact (org_id, vendor_id);
CREATE INDEX ix_vendor_contact_removed_by ON app.vendor_contact (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.vendor_contact ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.vendor_contact FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.vendor_contact AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.vendor_contact FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.vendor_contact TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.vendor_contact FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.vendor_contact FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.vendor_contact FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.vendor_contact FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'vendor_id', 'created_at', 'created_by');

-- a removed contact is final (WW001). Fires first (name order).
CREATE FUNCTION app.tg_vendor_contact_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'vendor contact % is removed and cannot change', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_contact_removed_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_vendor_contact_rules BEFORE UPDATE ON app.vendor_contact
  FOR EACH ROW EXECUTE FUNCTION app.tg_vendor_contact_rules();

-- ---------------------------------------------------------------- 3. vendor_insurance_certificate (D15)
CREATE TABLE app.vendor_insurance_certificate (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  vendor_id uuid NOT NULL,
  file_object_id uuid NOT NULL,
  insurer text CHECK (insurer IS NULL OR char_length(btrim(insurer)) BETWEEN 1 AND 120),
  policy_number text CHECK (policy_number IS NULL OR char_length(btrim(policy_number)) BETWEEN 1 AND 60),
  effective_on date,
  expires_on date NOT NULL,
  superseded_at timestamptz,
  superseded_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT pk_vendor_insurance_certificate PRIMARY KEY (org_id, id);
-- the expiry is never before the effective date (422 expiry_before_effective)
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT ck_vendor_insurance_certificate_dates CHECK (effective_on IS NULL OR expires_on >= effective_on);
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT ck_vendor_insurance_certificate_superseded CHECK ((superseded_at IS NULL) = (superseded_by IS NULL));
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT fk_vendor_insurance_certificate_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT fk_vendor_insurance_certificate_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT fk_vendor_insurance_certificate_file_object_id FOREIGN KEY (org_id, file_object_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.vendor_insurance_certificate ADD CONSTRAINT fk_vendor_insurance_certificate_superseded_by FOREIGN KEY (org_id, superseded_by) REFERENCES app.app_user (org_id, id);
-- the current certificates of a vendor, latest expiry first (the insurance check on submit, approve and send)
CREATE INDEX ix_vendor_insurance_certificate_vendor_id ON app.vendor_insurance_certificate (org_id, vendor_id, expires_on DESC);
-- the expiry reminder sweep (current certificates by expiry)
CREATE INDEX ix_vendor_insurance_certificate_expiry ON app.vendor_insurance_certificate (org_id, expires_on) WHERE superseded_at IS NULL;
CREATE INDEX ix_vendor_insurance_certificate_file_object_id ON app.vendor_insurance_certificate (org_id, file_object_id);
CREATE INDEX ix_vendor_insurance_certificate_superseded_by ON app.vendor_insurance_certificate (org_id, superseded_by) WHERE superseded_by IS NOT NULL;
ALTER TABLE app.vendor_insurance_certificate ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.vendor_insurance_certificate FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.vendor_insurance_certificate AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.vendor_insurance_certificate FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.vendor_insurance_certificate TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.vendor_insurance_certificate FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.vendor_insurance_certificate FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.vendor_insurance_certificate FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.vendor_insurance_certificate FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'vendor_id', 'file_object_id', 'created_at', 'created_by');

-- a certificate is never edited: only the supersede (who and when) is written, once, and never undone (WW001). Fires first.
CREATE FUNCTION app.tg_vendor_insurance_certificate_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','superseded_at','superseded_by'];
BEGIN
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)
     OR (OLD.superseded_at IS NOT NULL AND (NEW.superseded_at, NEW.superseded_by) IS DISTINCT FROM (OLD.superseded_at, OLD.superseded_by)) THEN
    RAISE EXCEPTION 'vendor insurance certificate % is not edited (add a new certificate; a supersede is final)', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_insurance_certificate_frozen';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_vendor_insurance_certificate_rules BEFORE UPDATE ON app.vendor_insurance_certificate
  FOR EACH ROW EXECUTE FUNCTION app.tg_vendor_insurance_certificate_rules();

-- ---------------------------------------------------------------- 4. part_vendor (D14, F-20)
CREATE TABLE app.part_vendor (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  vendor_id uuid NOT NULL,
  preferred boolean DEFAULT false NOT NULL,
  lead_time_days integer CHECK (lead_time_days IS NULL OR lead_time_days BETWEEN 0 AND 730),
  min_order_qty numeric(18,4) CHECK (min_order_qty IS NULL OR min_order_qty > 0),
  order_multiple numeric(18,4) CHECK (order_multiple IS NULL OR order_multiple > 0),
  purchase_unit_id uuid,
  active boolean DEFAULT true NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_vendor ADD CONSTRAINT pk_part_vendor PRIMARY KEY (org_id, id);
-- removed exactly when inactive, with who and when
ALTER TABLE app.part_vendor ADD CONSTRAINT ck_part_vendor_removed CHECK (
  active = (removed_at IS NULL) AND (removed_at IS NULL) = (removed_by IS NULL));
-- only an active link is preferred (clear preferred when removing)
ALTER TABLE app.part_vendor ADD CONSTRAINT ck_part_vendor_preferred_active CHECK (NOT preferred OR active);
ALTER TABLE app.part_vendor ADD CONSTRAINT fk_part_vendor_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_vendor ADD CONSTRAINT fk_part_vendor_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_vendor ADD CONSTRAINT fk_part_vendor_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.part_vendor ADD CONSTRAINT fk_part_vendor_purchase_unit_id FOREIGN KEY (org_id, purchase_unit_id) REFERENCES app.unit_of_measure (org_id, id);
ALTER TABLE app.part_vendor ADD CONSTRAINT fk_part_vendor_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one active link per part and vendor (422 part_vendor_exists)
CREATE UNIQUE INDEX ux_part_vendor_live ON app.part_vendor (org_id, part_id, vendor_id) WHERE active;
-- one preferred vendor per part (F-06: the reorder job groups by it)
CREATE UNIQUE INDEX ux_part_vendor_preferred ON app.part_vendor (org_id, part_id) WHERE preferred AND active;
CREATE INDEX ix_part_vendor_part_id ON app.part_vendor (org_id, part_id);
CREATE INDEX ix_part_vendor_vendor_id ON app.part_vendor (org_id, vendor_id, active);
CREATE INDEX ix_part_vendor_purchase_unit_id ON app.part_vendor (org_id, purchase_unit_id) WHERE purchase_unit_id IS NOT NULL;
CREATE INDEX ix_part_vendor_removed_by ON app.part_vendor (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.part_vendor ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_vendor FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_vendor AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_vendor FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_vendor TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_vendor FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_vendor FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_vendor FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_vendor FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'vendor_id', 'created_at', 'created_by');

-- a removed link is final; a re-link is a new row (WW001). Fires first (name order).
CREATE FUNCTION app.tg_part_vendor_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF NOT OLD.active AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'part vendor link % is removed and cannot change', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_vendor_removed_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_part_vendor_rules BEFORE UPDATE ON app.part_vendor
  FOR EACH ROW EXECUTE FUNCTION app.tg_part_vendor_rules();

-- ---------------------------------------------------------------- 5. part_price (D14, append-only)
CREATE TABLE app.part_price (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  vendor_id uuid NOT NULL,
  unit_price_usd numeric(14,4) CHECK (unit_price_usd >= 0) NOT NULL,
  purchase_unit_id uuid,
  effective_on date NOT NULL,
  source text CHECK (source IN ('receipt','manual','import')) NOT NULL,
  receipt_line_id uuid,
  recorded_by uuid NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.part_price ADD CONSTRAINT pk_part_price PRIMARY KEY (org_id, id);
-- a receipt price names its receipt line; a manual or imported price does not
ALTER TABLE app.part_price ADD CONSTRAINT ck_part_price_source CHECK ((source = 'receipt') = (receipt_line_id IS NOT NULL));
ALTER TABLE app.part_price ADD CONSTRAINT fk_part_price_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_price ADD CONSTRAINT fk_part_price_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_price ADD CONSTRAINT fk_part_price_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.part_price ADD CONSTRAINT fk_part_price_purchase_unit_id FOREIGN KEY (org_id, purchase_unit_id) REFERENCES app.unit_of_measure (org_id, id);
-- one price per receipt line (a retried receipt never records twice)
CREATE UNIQUE INDEX ux_part_price_receipt_line ON app.part_price (org_id, receipt_line_id) WHERE receipt_line_id IS NOT NULL;
-- the current price of a part at a vendor: latest effective date, then latest recorded
CREATE INDEX ix_part_price_current ON app.part_price (org_id, part_id, vendor_id, effective_on DESC, recorded_at DESC);
CREATE INDEX ix_part_price_vendor_id ON app.part_price (org_id, vendor_id, effective_on DESC);
CREATE INDEX ix_part_price_purchase_unit_id ON app.part_price (org_id, purchase_unit_id) WHERE purchase_unit_id IS NOT NULL;
ALTER TABLE app.part_price ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_price FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_price AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_price FROM PUBLIC;
GRANT SELECT, INSERT ON app.part_price TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.part_price FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_price FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_price FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 6. part_supplier_number.vendor_id key (A8)
ALTER TABLE app.part_supplier_number ADD CONSTRAINT fk_part_supplier_number_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id) NOT VALID;
ALTER TABLE app.part_supplier_number VALIDATE CONSTRAINT fk_part_supplier_number_vendor_id;

-- ---------------------------------------------------------------- 7. reminder_log.item_type (PMS-22 insurance expiry)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
