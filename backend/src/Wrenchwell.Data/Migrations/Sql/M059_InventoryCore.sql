-- M059 (Run 5 round R1, inventory core: INV-01, INV-06, INV-07, INV-08, INV-09, INV-10, INV-11, INV-12; Run 5 Architecture
-- Addendum D2 to D7, D10, D11, D21, D23 to D26, D29, amendments A1 to A8; R1 build contract section 1). Additive only;
-- M001-M058 are not edited (the two CHECKs below are dropped and re-added under the same name with every earlier value
-- kept, NOT VALID then validated; no earlier function, trigger or table is re-created). Nothing is deleted.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate, the common
-- audit columns, an index on every foreign key; mutable tables carry row_version with tg_bump_row_version and
-- tg_immutable_keys. All quantities are exact decimals: numeric(18,4) quantities, numeric(18,6) factors, numeric(14,4) USD.
-- 1. platform.permission action CHECK gains receive, issue, adjust, transfer, count, order (D23; the 27 M046 verbs kept).
--    The permission ROWS come from system-seed.json (area_actions) through SystemSeeder, not here.
-- 2. app.numbering_sequence applies_to gains requisition, purchase_order, receipt, count_sheet, transfer, part_code,
--    bin_code (D24, contract section 7; the M056 list kept). The sequence rows come from baseline-config.json.
-- 3. app.unit_of_measure (D3): an organization's unit list. code 1 to 12, no whitespace, unique per organization ignoring
--    case (code_key, uq_unit_of_measure_code); name 1 to 60; kind count | weight | volume | length | time | other; scale
--    0 to 4 (decimal places of a quantity in this unit); active; seeded (a baseline unit). code and seeded immutable (WW003).
-- 4. app.part (D2, D7, INV-01): part_number 1 to 64 without surrounding blanks, unique among ACTIVE parts ignoring case
--    (ux_part_number_live, 23505); description 1 to 200; manufacturer, manufacturer_part_number; category (a config list
--    value); base_unit (unit_of_measure); hazardous; shelf_life_days 1 to 3650; criticality_derived A | B | C (written by the
--    BOM link recompute); criticality_override with its reason (3 to 500), who and when: all four set or all four null
--    (ck_part_criticality_override); count_tier A | B | C; short_code (numbering part_code, "P-" + 6 digits) unique per
--    organization and immutable (WW003); status active | retired with retired_at, retired_by and retired_reason exactly
--    when retired (ck_part_retired; a reactivation clears them); first_transaction_at (set by the service with the first
--    ledger row): once set it never changes, and part_number and base_unit_id are frozen (tg_part_frozen_after_first_txn,
--    WW001, labelled ck_part_number_frozen / ck_part_base_unit_frozen / ck_part_first_transaction); created_actor_kind.
-- 5. app.part_uom_conversion (D3): unit to base unit factor (> 0, numeric(18,6)), for purchase and/or for issue; one live
--    conversion per part and unit (ux_part_uom_conversion_live). Immutable except the retire (retired_at and retired_by
--    together); a retired row is final (tg_a_part_uom_conversion_frozen, WW001).
-- 6. app.part_supplier_number (A8): supplier name text and/or vendor_id (no key until R3), supplier part number 1 to 64,
--    note; one live number per part, supplier and number ignoring case (ux_part_supplier_number_live). Retire only; a
--    retired row is final (tg_a_part_supplier_number_retired, WW001). part_id immutable (WW003).
-- 7. app.stock_location (D4, INV-09): storeroom (of a site, no parent) or bin (of a storeroom of the SAME site,
--    fk_stock_location_parent_id over (org_id, site_id, parent_id)). code 1 to 24 without whitespace: unique per site among
--    active storerooms and per storeroom among active bins, ignoring case; name required on a storeroom; one active default
--    storeroom per site; short_code (numbering bin_code, "B-" + 6 digits) exactly on bins, unique per organization;
--    status active | closed with closed_at, closed_by, closed_reason (3 to 500) exactly when closed. tg_a_stock_location_rules
--    (WW001): inserted active; a bin's parent is an active storeroom (ck_stock_location_parent); active > closed only, a
--    closed row is frozen (never reopened, A6); a storeroom closes only when all its bins are closed
--    (ck_stock_location_open_bins). kind, site_id, parent_id and short_code immutable (WW003).
-- 8. app.part_storeroom_setting (D15, A8): min, max (max >= min), lead time 0 to 730 days, safety stock, reorder flag and a
--    default bin that is a bin OF that storeroom (fk over (org_id, storeroom_id, default_bin_id)); one row per part and
--    storeroom.
-- 9. app.part_cost (D6): the organization-wide moving average and last receipt cost of a part, one row per part
--    (uq_part_cost_part). Written by the receive path in the same transaction as the ledger row.
-- 10. app.stock_transaction (D5, APPEND-ONLY): kind receive | issue | return | scrap | adjust | transfer_out | transfer_in |
--    opening; quantity_base (base unit, never 0) signed by kind (ck_stock_transaction_sign: in-kinds > 0, out-kinds < 0,
--    adjust either); entered quantity and unit; unit cost snapshot; reason; source; work order / asset context; a reversal
--    (kind adjust) names the reversed row, a return (kind return) names its issue; negative_override; idempotency_key unique
--    per organization ("<X-Client-Operation-Id>:<seq>", 1 to 220 characters, uq_stock_transaction_idempotency); site_id is the snapshot of the
--    bin's site (fk over (org_id, site_id, bin_id)). ww_app holds SELECT and INSERT only; platform.tg_reject_update (WW001),
--    tg_reject_delete (WW002), tg_reject_truncate. tg_a_stock_transaction_check (BEFORE INSERT, WW001): the bin is an active
--    bin (ck_stock_transaction_bin); a reversal reverses a non-reversal row of the same part and bin with the opposite sign
--    (ck_stock_transaction_reversal); a return names an issue of the same part (ck_stock_transaction_return).
-- 11. app.stock_balance (D5, projection): on hand per part and bin, one row per (org_id, part_id, bin_id)
--    (uq_stock_balance_part_bin; an id column is kept like every other table so tg_immutable_keys and the (org_id, id) key
--    convention hold). ww_app holds SELECT only. Written ONLY by app.tg_stock_balance_apply (AFTER INSERT on
--    stock_transaction, same transaction): SECURITY DEFINER owned by ww_owner (the migration role, as the M033 / M036
--    resolvers), search_path pg_catalog, app, pg_temp. Because the table is FORCE RLS and ww_tenant_isolation names ww_app
--    only, the owner policy ww_owner_balance (FOR ALL TO ww_owner, the same org_id = app.org_id test) lets the definer
--    upsert the row of the CURRENT organization only; the ledger row itself already passed ww_tenant_isolation, so
--    NEW.org_id is that organization. When the new on hand is below zero and the row is not a negative override, the
--    function raises SQLSTATE WW010 'insufficient_stock' (labelled ck_stock_balance_on_hand) and the whole insert rolls back
--    (the service checks first and answers 409; this is the backstop).
-- 12. app.stock_reservation (D10; table only in R1, logic in R2): part, storeroom, the work order part line or PM part line
--    it serves, quantity > 0, fulfilled 0 to quantity, backorder >= 0, state active | fulfilled | released | flagged_aged,
--    released_reason only when released, state_changed_at.
-- Not here, by design: config_list kinds 'category' and 'reason' exist since M006 and owning_area has no value CHECK (only a
-- length): no change. Units, numbering rows, lists, permissions, rule sets and record types are seeded by SystemSeeder /
-- ConfigBaseline / TenantBaselineUpgrades (system-seed.json, baseline-config.json), not here.
-- Locks: platform.permission and app.numbering_sequence are small (one CHECK each, NOT VALID then validated). Every other
-- object is a new, empty table.

-- ---------------------------------------------------------------- 1. permission verbs (D23)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable',
  'receive','issue','adjust','transfer','count','order')) NOT VALID;
ALTER TABLE platform.permission VALIDATE CONSTRAINT permission_action_check;

-- ---------------------------------------------------------------- 2. numbering kinds (D24)
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request',
  'pm_schedule',
  'inspection_instance',
  'automation_rule',
  'project',
  'requisition','purchase_order','receipt','count_sheet','transfer','part_code','bin_code')) NOT VALID;
ALTER TABLE app.numbering_sequence VALIDATE CONSTRAINT numbering_sequence_applies_to_check;

-- ---------------------------------------------------------------- 3. unit_of_measure
CREATE TABLE app.unit_of_measure (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (char_length(code) BETWEEN 1 AND 12 AND code !~ '\s') NOT NULL,
  code_key text GENERATED ALWAYS AS (lower(code)) STORED NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 60) NOT NULL,
  kind text CHECK (kind IN ('count','weight','volume','length','time','other')) NOT NULL,
  scale smallint DEFAULT 0 CHECK (scale BETWEEN 0 AND 4) NOT NULL,
  active boolean DEFAULT true NOT NULL,
  seeded boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.unit_of_measure ADD CONSTRAINT pk_unit_of_measure PRIMARY KEY (org_id, id);
-- the unit code is unique per organization ignoring case (23505)
ALTER TABLE app.unit_of_measure ADD CONSTRAINT uq_unit_of_measure_code UNIQUE (org_id, code_key);
ALTER TABLE app.unit_of_measure ADD CONSTRAINT fk_unit_of_measure_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.unit_of_measure ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.unit_of_measure FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.unit_of_measure AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.unit_of_measure FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.unit_of_measure TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.unit_of_measure FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.unit_of_measure FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.unit_of_measure FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.unit_of_measure FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'code', 'seeded', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 4. part
CREATE TABLE app.part (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_number text CHECK (char_length(part_number) BETWEEN 1 AND 64 AND part_number = btrim(part_number)) NOT NULL,
  part_number_key text GENERATED ALWAYS AS (lower(part_number)) STORED NOT NULL,
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  manufacturer text CHECK (manufacturer IS NULL OR char_length(btrim(manufacturer)) BETWEEN 1 AND 120),
  manufacturer_part_number text CHECK (manufacturer_part_number IS NULL OR char_length(btrim(manufacturer_part_number)) BETWEEN 1 AND 64),
  category_id uuid,
  base_unit_id uuid NOT NULL,
  hazardous boolean DEFAULT false NOT NULL,
  shelf_life_days integer CHECK (shelf_life_days IS NULL OR shelf_life_days BETWEEN 1 AND 3650),
  criticality_derived character(1) CHECK (criticality_derived IS NULL OR criticality_derived IN ('A','B','C')),
  criticality_override character(1) CHECK (criticality_override IS NULL OR criticality_override IN ('A','B','C')),
  criticality_override_reason text CHECK (criticality_override_reason IS NULL OR char_length(btrim(criticality_override_reason)) BETWEEN 3 AND 500),
  criticality_override_by uuid,
  criticality_override_at timestamptz,
  count_tier character(1) CHECK (count_tier IS NULL OR count_tier IN ('A','B','C')),
  short_code text CHECK (char_length(short_code) BETWEEN 1 AND 20) NOT NULL,
  status text DEFAULT 'active' CHECK (status IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  first_transaction_at timestamptz,
  created_actor_kind text DEFAULT 'human' CHECK (created_actor_kind IN ('human','import','rule','system','sync')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part ADD CONSTRAINT pk_part PRIMARY KEY (org_id, id);
-- the label short code (P-000001) is unique per organization and never reused
ALTER TABLE app.part ADD CONSTRAINT uq_part_short_code UNIQUE (org_id, short_code);
-- an override is recorded with its value, reason, who and when, or not at all (clearing it clears all four)
ALTER TABLE app.part ADD CONSTRAINT ck_part_criticality_override CHECK (
  (criticality_override IS NULL) = (criticality_override_reason IS NULL)
  AND (criticality_override_reason IS NULL) = (criticality_override_by IS NULL)
  AND (criticality_override_by IS NULL) = (criticality_override_at IS NULL));
-- retired exactly with when, who and why (a reactivation clears them)
ALTER TABLE app.part ADD CONSTRAINT ck_part_retired CHECK (
  (status = 'retired') = (retired_at IS NOT NULL) AND (retired_at IS NULL) = (retired_by IS NULL)
  AND (retired_at IS NULL) = (retired_reason IS NULL));
ALTER TABLE app.part ADD CONSTRAINT fk_part_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part ADD CONSTRAINT fk_part_category_id FOREIGN KEY (org_id, category_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.part ADD CONSTRAINT fk_part_base_unit_id FOREIGN KEY (org_id, base_unit_id) REFERENCES app.unit_of_measure (org_id, id);
ALTER TABLE app.part ADD CONSTRAINT fk_part_criticality_override_by FOREIGN KEY (org_id, criticality_override_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.part ADD CONSTRAINT fk_part_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the part number is unique among the organization's active parts, ignoring case (a retired part frees its number)
CREATE UNIQUE INDEX ux_part_number_live ON app.part (org_id, part_number_key) WHERE status = 'active';
-- the parts list search (part number prefix, description prefix) and filters
CREATE INDEX ix_part_number_key ON app.part (org_id, part_number_key text_pattern_ops);
CREATE INDEX ix_part_description ON app.part (org_id, lower(description) text_pattern_ops);
CREATE INDEX ix_part_status ON app.part (org_id, status);
CREATE INDEX ix_part_category_id ON app.part (org_id, category_id) WHERE category_id IS NOT NULL;
CREATE INDEX ix_part_base_unit_id ON app.part (org_id, base_unit_id);
CREATE INDEX ix_part_criticality_override_by ON app.part (org_id, criticality_override_by) WHERE criticality_override_by IS NOT NULL;
CREATE INDEX ix_part_retired_by ON app.part (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.part ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'short_code', 'created_actor_kind', 'created_at', 'created_by');

-- D2 / D3: after the first ledger row the part number and the base unit are frozen, and the first-transaction time is
-- written once (WW001, labelled; the service answers 409 part_number_frozen_by_history / unit_frozen_by_history).
CREATE FUNCTION app.tg_part_frozen_after_first_txn() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.first_transaction_at IS NOT NULL THEN
    IF NEW.first_transaction_at IS DISTINCT FROM OLD.first_transaction_at THEN
      RAISE EXCEPTION 'part %: the first transaction time is written once', OLD.part_number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_first_transaction';
    END IF;
    IF NEW.part_number IS DISTINCT FROM OLD.part_number THEN
      RAISE EXCEPTION 'part %: the part number is frozen by its stock history', OLD.part_number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_number_frozen';
    END IF;
    IF NEW.base_unit_id IS DISTINCT FROM OLD.base_unit_id THEN
      RAISE EXCEPTION 'part %: the base unit is frozen by its stock history', OLD.part_number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_base_unit_frozen';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_part_frozen_after_first_txn BEFORE UPDATE ON app.part
  FOR EACH ROW EXECUTE FUNCTION app.tg_part_frozen_after_first_txn();

-- ---------------------------------------------------------------- 5. part_uom_conversion
CREATE TABLE app.part_uom_conversion (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  unit_id uuid NOT NULL,
  factor_to_base numeric(18,6) CHECK (factor_to_base > 0) NOT NULL,
  for_purchase boolean DEFAULT false NOT NULL,
  for_issue boolean DEFAULT false NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT pk_part_uom_conversion PRIMARY KEY (org_id, id);
-- a conversion serves purchasing, issuing or both
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT ck_part_uom_conversion_use CHECK (for_purchase OR for_issue);
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT ck_part_uom_conversion_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT fk_part_uom_conversion_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT fk_part_uom_conversion_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT fk_part_uom_conversion_unit_id FOREIGN KEY (org_id, unit_id) REFERENCES app.unit_of_measure (org_id, id);
ALTER TABLE app.part_uom_conversion ADD CONSTRAINT fk_part_uom_conversion_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one live conversion per part and unit
CREATE UNIQUE INDEX ux_part_uom_conversion_live ON app.part_uom_conversion (org_id, part_id, unit_id) WHERE retired_at IS NULL;
CREATE INDEX ix_part_uom_conversion_part_id ON app.part_uom_conversion (org_id, part_id);
CREATE INDEX ix_part_uom_conversion_unit_id ON app.part_uom_conversion (org_id, unit_id);
CREATE INDEX ix_part_uom_conversion_retired_by ON app.part_uom_conversion (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.part_uom_conversion ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_uom_conversion FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_uom_conversion AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_uom_conversion FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_uom_conversion TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_uom_conversion FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_uom_conversion FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_uom_conversion FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_uom_conversion FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'unit_id', 'created_at', 'created_by');

-- D3: a conversion is never edited (a new unit or factor is a new row); only the retire may change it, and a retired row
-- is final (WW001). Fires first (name order: tg_a_ < tg_bump_ < tg_immutable_).
CREATE FUNCTION app.tg_part_uom_conversion_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  retire_cols text[] := ARRAY['retired_at','retired_by'];
BEGIN
  IF OLD.retired_at IS NOT NULL THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'unit conversion % is retired and cannot change', OLD.id USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF (to_jsonb(NEW) - keep_cols - retire_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols - retire_cols) THEN
    RAISE EXCEPTION 'unit conversion % cannot be edited (add a new conversion instead)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_part_uom_conversion_frozen BEFORE UPDATE ON app.part_uom_conversion
  FOR EACH ROW EXECUTE FUNCTION app.tg_part_uom_conversion_frozen();

-- ---------------------------------------------------------------- 6. part_supplier_number (A8)
CREATE TABLE app.part_supplier_number (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  supplier_name text CHECK (supplier_name IS NULL OR char_length(btrim(supplier_name)) BETWEEN 1 AND 120),
  vendor_id uuid,
  supplier_part_number text CHECK (char_length(btrim(supplier_part_number)) BETWEEN 1 AND 64) NOT NULL,
  supplier_part_number_key text GENERATED ALWAYS AS (lower(supplier_part_number)) STORED NOT NULL,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 300),
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_supplier_number ADD CONSTRAINT pk_part_supplier_number PRIMARY KEY (org_id, id);
-- a supplier is named by text, by a vendor (R3 adds the vendor key) or both
ALTER TABLE app.part_supplier_number ADD CONSTRAINT ck_part_supplier_number_supplier CHECK (supplier_name IS NOT NULL OR vendor_id IS NOT NULL);
ALTER TABLE app.part_supplier_number ADD CONSTRAINT ck_part_supplier_number_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.part_supplier_number ADD CONSTRAINT fk_part_supplier_number_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_supplier_number ADD CONSTRAINT fk_part_supplier_number_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_supplier_number ADD CONSTRAINT fk_part_supplier_number_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one live number per part, supplier (vendor, else the name ignoring case) and number ignoring case
CREATE UNIQUE INDEX ux_part_supplier_number_live ON app.part_supplier_number (
  org_id, part_id, coalesce(vendor_id::text, lower(supplier_name)), supplier_part_number_key) WHERE retired_at IS NULL;
CREATE INDEX ix_part_supplier_number_part_id ON app.part_supplier_number (org_id, part_id);
-- the parts search by supplier part number
CREATE INDEX ix_part_supplier_number_key ON app.part_supplier_number (org_id, supplier_part_number_key text_pattern_ops);
CREATE INDEX ix_part_supplier_number_vendor_id ON app.part_supplier_number (org_id, vendor_id) WHERE vendor_id IS NOT NULL;
CREATE INDEX ix_part_supplier_number_retired_by ON app.part_supplier_number (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.part_supplier_number ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_supplier_number FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_supplier_number AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_supplier_number FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_supplier_number TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_supplier_number FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_supplier_number FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_supplier_number FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_supplier_number FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'created_at', 'created_by');

-- a retired supplier number is final; only the row version bookkeeping may change (WW001). Fires first (name order).
CREATE FUNCTION app.tg_part_supplier_number_retired() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.retired_at IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'supplier part number % is retired and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_part_supplier_number_retired BEFORE UPDATE ON app.part_supplier_number
  FOR EACH ROW EXECUTE FUNCTION app.tg_part_supplier_number_retired();

-- ---------------------------------------------------------------- 7. stock_location (storerooms and bins)
CREATE TABLE app.stock_location (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kind text CHECK (kind IN ('storeroom','bin')) NOT NULL,
  site_id uuid NOT NULL,
  parent_id uuid,
  code text CHECK (char_length(code) BETWEEN 1 AND 24 AND code !~ '\s') NOT NULL,
  code_key text GENERATED ALWAYS AS (lower(code)) STORED NOT NULL,
  name text CHECK (name IS NULL OR char_length(btrim(name)) BETWEEN 1 AND 120),
  description text CHECK (description IS NULL OR char_length(btrim(description)) BETWEEN 1 AND 500),
  is_default boolean DEFAULT false NOT NULL,
  short_code text CHECK (short_code IS NULL OR char_length(short_code) BETWEEN 1 AND 20),
  status text DEFAULT 'active' CHECK (status IN ('active','closed')) NOT NULL,
  closed_at timestamptz,
  closed_by uuid,
  closed_reason text CHECK (closed_reason IS NULL OR char_length(btrim(closed_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.stock_location ADD CONSTRAINT pk_stock_location PRIMARY KEY (org_id, id);
-- the keys that name a location together with its site (a bin of the same site; the ledger's site snapshot) and with its
-- storeroom (a default bin of THAT storeroom)
ALTER TABLE app.stock_location ADD CONSTRAINT uq_stock_location_site_id UNIQUE (org_id, site_id, id);
ALTER TABLE app.stock_location ADD CONSTRAINT uq_stock_location_parent_id UNIQUE (org_id, parent_id, id);
-- the bin label short code (B-000001) is unique per organization and never reused
ALTER TABLE app.stock_location ADD CONSTRAINT uq_stock_location_short_code UNIQUE (org_id, short_code);
-- a storeroom has no parent; a bin has one
ALTER TABLE app.stock_location ADD CONSTRAINT ck_stock_location_kind_parent CHECK (
  (kind = 'storeroom' AND parent_id IS NULL) OR (kind = 'bin' AND parent_id IS NOT NULL));
-- a storeroom is named; a bin may be known by its code alone
ALTER TABLE app.stock_location ADD CONSTRAINT ck_stock_location_name CHECK (kind = 'bin' OR name IS NOT NULL);
-- bins (and only bins) carry a label short code
ALTER TABLE app.stock_location ADD CONSTRAINT ck_stock_location_short_code CHECK ((kind = 'bin') = (short_code IS NOT NULL));
-- only a storeroom is a site's default
ALTER TABLE app.stock_location ADD CONSTRAINT ck_stock_location_default CHECK (kind = 'storeroom' OR NOT is_default);
-- closed exactly with when, who and why
ALTER TABLE app.stock_location ADD CONSTRAINT ck_stock_location_closed CHECK (
  (status = 'closed') = (closed_at IS NOT NULL) AND (closed_at IS NULL) = (closed_by IS NULL)
  AND (closed_at IS NULL) = (closed_reason IS NULL));
ALTER TABLE app.stock_location ADD CONSTRAINT fk_stock_location_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.stock_location ADD CONSTRAINT fk_stock_location_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
-- a bin's storeroom is at the bin's site
ALTER TABLE app.stock_location ADD CONSTRAINT fk_stock_location_parent_id FOREIGN KEY (org_id, site_id, parent_id) REFERENCES app.stock_location (org_id, site_id, id);
ALTER TABLE app.stock_location ADD CONSTRAINT fk_stock_location_closed_by FOREIGN KEY (org_id, closed_by) REFERENCES app.app_user (org_id, id);
-- codes are unique per site among active storerooms and per storeroom among active bins, ignoring case
CREATE UNIQUE INDEX ux_stock_location_storeroom_code ON app.stock_location (org_id, site_id, code_key) WHERE kind = 'storeroom' AND status = 'active';
CREATE UNIQUE INDEX ux_stock_location_bin_code ON app.stock_location (org_id, parent_id, code_key) WHERE kind = 'bin' AND status = 'active';
-- one active default storeroom per site
CREATE UNIQUE INDEX ux_stock_location_default ON app.stock_location (org_id, site_id) WHERE kind = 'storeroom' AND is_default AND status = 'active';
CREATE INDEX ix_stock_location_site_id ON app.stock_location (org_id, site_id, kind, status);
CREATE INDEX ix_stock_location_parent_id ON app.stock_location (org_id, parent_id) WHERE parent_id IS NOT NULL;
CREATE INDEX ix_stock_location_closed_by ON app.stock_location (org_id, closed_by) WHERE closed_by IS NOT NULL;
ALTER TABLE app.stock_location ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.stock_location FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.stock_location AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.stock_location FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.stock_location TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.stock_location FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.stock_location FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.stock_location FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.stock_location FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kind', 'site_id', 'parent_id', 'short_code', 'created_at', 'created_by');

-- D4 / A6 (WW001, labelled where the service maps the refusal): inserted active; a bin goes into an active storeroom
-- (409 location_closed); active > closed only and a closed row is frozen (never reopened); a storeroom closes only after
-- all its bins are closed. Fires first (name order: tg_a_ < tg_bump_ < tg_immutable_).
CREATE FUNCTION app.tg_stock_location_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  p_kind text;
  p_status text;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.status <> 'active' THEN
      RAISE EXCEPTION 'stock location %: a new location is saved as active', NEW.code USING ERRCODE = 'WW001';
    END IF;
    IF NEW.kind = 'bin' THEN
      SELECT l.kind, l.status INTO p_kind, p_status FROM app.stock_location l
        WHERE l.org_id = NEW.org_id AND l.id = NEW.parent_id FOR SHARE;
      -- a missing parent is the key's error (23503)
      IF FOUND AND (p_kind <> 'storeroom' OR p_status <> 'active') THEN
        RAISE EXCEPTION 'stock location %: a bin belongs to an active storeroom', NEW.code
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_location_parent';
      END IF;
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.status = 'closed' THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'stock location % is closed and cannot change (create a new location instead)', OLD.code USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.status = 'closed' AND OLD.kind = 'storeroom' AND EXISTS (
       SELECT 1 FROM app.stock_location b WHERE b.org_id = OLD.org_id AND b.parent_id = OLD.id AND b.status = 'active') THEN
    RAISE EXCEPTION 'storeroom %: close its bins first', OLD.code USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_location_open_bins';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_stock_location_rules BEFORE INSERT OR UPDATE ON app.stock_location
  FOR EACH ROW EXECUTE FUNCTION app.tg_stock_location_rules();

-- ---------------------------------------------------------------- 8. part_storeroom_setting
CREATE TABLE app.part_storeroom_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  storeroom_id uuid NOT NULL,
  min_quantity numeric(18,4) CHECK (min_quantity IS NULL OR min_quantity >= 0),
  max_quantity numeric(18,4) CHECK (max_quantity IS NULL OR max_quantity >= 0),
  lead_time_days integer CHECK (lead_time_days IS NULL OR lead_time_days BETWEEN 0 AND 730),
  safety_stock numeric(18,4) CHECK (safety_stock IS NULL OR safety_stock >= 0),
  reorder_enabled boolean DEFAULT true NOT NULL,
  default_bin_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT pk_part_storeroom_setting PRIMARY KEY (org_id, id);
-- one setting per part and storeroom (the PUT upsert target)
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT uq_part_storeroom_setting_part UNIQUE (org_id, part_id, storeroom_id);
-- the maximum is not below the minimum (422 max_below_min)
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT ck_part_storeroom_setting_min_max CHECK (max_quantity IS NULL OR min_quantity IS NULL OR max_quantity >= min_quantity);
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT fk_part_storeroom_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT fk_part_storeroom_setting_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT fk_part_storeroom_setting_storeroom_id FOREIGN KEY (org_id, storeroom_id) REFERENCES app.stock_location (org_id, id);
-- the default bin is a bin OF that storeroom
ALTER TABLE app.part_storeroom_setting ADD CONSTRAINT fk_part_storeroom_setting_default_bin_id FOREIGN KEY (org_id, storeroom_id, default_bin_id) REFERENCES app.stock_location (org_id, parent_id, id);
CREATE INDEX ix_part_storeroom_setting_storeroom_id ON app.part_storeroom_setting (org_id, storeroom_id);
CREATE INDEX ix_part_storeroom_setting_default_bin_id ON app.part_storeroom_setting (org_id, default_bin_id) WHERE default_bin_id IS NOT NULL;
ALTER TABLE app.part_storeroom_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_storeroom_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_storeroom_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_storeroom_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_storeroom_setting TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_storeroom_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_storeroom_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_storeroom_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_storeroom_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'storeroom_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 9. part_cost (organization-wide moving average, D6)
CREATE TABLE app.part_cost (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  average_unit_cost_usd numeric(14,4) CHECK (average_unit_cost_usd IS NULL OR average_unit_cost_usd >= 0),
  last_receipt_unit_cost_usd numeric(14,4) CHECK (last_receipt_unit_cost_usd IS NULL OR last_receipt_unit_cost_usd >= 0),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_cost ADD CONSTRAINT pk_part_cost PRIMARY KEY (org_id, id);
-- one cost row per part (the natural key; the receive path locks it FOR UPDATE)
ALTER TABLE app.part_cost ADD CONSTRAINT uq_part_cost_part UNIQUE (org_id, part_id);
ALTER TABLE app.part_cost ADD CONSTRAINT fk_part_cost_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_cost ADD CONSTRAINT fk_part_cost_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_cost ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_cost FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_cost AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_cost FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_cost TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_cost FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_cost FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_cost FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_cost FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 10. stock_transaction (append-only ledger, D5)
CREATE TABLE app.stock_transaction (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kind text CHECK (kind IN ('receive','issue','return','scrap','adjust','transfer_out','transfer_in','opening')) NOT NULL,
  part_id uuid NOT NULL,
  bin_id uuid NOT NULL,
  site_id uuid NOT NULL,
  quantity_base numeric(18,4) CHECK (quantity_base <> 0) NOT NULL,
  entered_quantity numeric(18,4) CHECK (entered_quantity > 0) NOT NULL,
  entered_unit_id uuid NOT NULL,
  unit_cost_usd numeric(14,4) CHECK (unit_cost_usd IS NULL OR unit_cost_usd >= 0),
  reason_code_id uuid,
  reason_text text CHECK (reason_text IS NULL OR char_length(btrim(reason_text)) BETWEEN 3 AND 500),
  source_type text CHECK (source_type IN ('work_order_part_line','po_receipt_line','count_line','transfer_line','import_batch','manual')) NOT NULL,
  source_id uuid,
  work_order_id uuid,
  asset_id uuid,
  reverses_transaction_id uuid,
  return_of_transaction_id uuid,
  negative_override boolean DEFAULT false NOT NULL,
  expires_on date,
  import_batch_id uuid,
  idempotency_key text CHECK (char_length(idempotency_key) BETWEEN 1 AND 220) NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  actor_user_id uuid NOT NULL,
  actor_kind text CHECK (actor_kind IN ('human','import','rule','system','sync')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.stock_transaction ADD CONSTRAINT pk_stock_transaction PRIMARY KEY (org_id, id);
-- one ledger row per client operation and sequence ("<X-Client-Operation-Id>:<seq>"); a retry finds the first row
ALTER TABLE app.stock_transaction ADD CONSTRAINT uq_stock_transaction_idempotency UNIQUE (org_id, idempotency_key);
-- the sign follows the kind: stock in > 0, stock out < 0, an adjustment (and a reversal) either way
ALTER TABLE app.stock_transaction ADD CONSTRAINT ck_stock_transaction_sign CHECK (
  (kind IN ('receive','return','transfer_in','opening') AND quantity_base > 0)
  OR (kind IN ('issue','scrap','transfer_out') AND quantity_base < 0)
  OR kind = 'adjust');
-- a reversal is an adjustment (A8: no ninth kind); a return is a return; neither names itself
ALTER TABLE app.stock_transaction ADD CONSTRAINT ck_stock_transaction_reverses CHECK (
  reverses_transaction_id IS NULL OR (kind = 'adjust' AND reverses_transaction_id <> id));
ALTER TABLE app.stock_transaction ADD CONSTRAINT ck_stock_transaction_return_of CHECK (
  return_of_transaction_id IS NULL OR (kind = 'return' AND return_of_transaction_id <> id));
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_bin_id FOREIGN KEY (org_id, bin_id) REFERENCES app.stock_location (org_id, id);
-- the site is the snapshot of the bin's site
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_site_id FOREIGN KEY (org_id, site_id, bin_id) REFERENCES app.stock_location (org_id, site_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_entered_unit_id FOREIGN KEY (org_id, entered_unit_id) REFERENCES app.unit_of_measure (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_reason_code_id FOREIGN KEY (org_id, reason_code_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
-- F-15: several partial reversals may name one row (not unique; the service caps their sum)
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_reverses_transaction_id FOREIGN KEY (org_id, reverses_transaction_id) REFERENCES app.stock_transaction (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_return_of_transaction_id FOREIGN KEY (org_id, return_of_transaction_id) REFERENCES app.stock_transaction (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_import_batch_id FOREIGN KEY (org_id, import_batch_id) REFERENCES app.import_batch (org_id, id);
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_actor_user_id FOREIGN KEY (org_id, actor_user_id) REFERENCES app.app_user (org_id, id);
-- the ledger of a part in a bin over time (the consistency check, the part detail)
CREATE INDEX ix_stock_transaction_part_bin ON app.stock_transaction (org_id, part_id, bin_id, recorded_at);
-- the ledger screen: newest first, by bin, by site
CREATE INDEX ix_stock_transaction_recorded_at ON app.stock_transaction (org_id, recorded_at DESC);
CREATE INDEX ix_stock_transaction_bin_id ON app.stock_transaction (org_id, bin_id, recorded_at);
CREATE INDEX ix_stock_transaction_site_id ON app.stock_transaction (org_id, site_id, bin_id);
-- "conversion in use": a unit entered on any row of the part
CREATE INDEX ix_stock_transaction_entered_unit_id ON app.stock_transaction (org_id, entered_unit_id, part_id);
CREATE INDEX ix_stock_transaction_reason_code_id ON app.stock_transaction (org_id, reason_code_id) WHERE reason_code_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_work_order_id ON app.stock_transaction (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_asset_id ON app.stock_transaction (org_id, asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_reverses_transaction_id ON app.stock_transaction (org_id, reverses_transaction_id) WHERE reverses_transaction_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_return_of_transaction_id ON app.stock_transaction (org_id, return_of_transaction_id) WHERE return_of_transaction_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_import_batch_id ON app.stock_transaction (org_id, import_batch_id) WHERE import_batch_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_source ON app.stock_transaction (org_id, source_type, source_id) WHERE source_id IS NOT NULL;
CREATE INDEX ix_stock_transaction_actor_user_id ON app.stock_transaction (org_id, actor_user_id);
-- the negative-override report
CREATE INDEX ix_stock_transaction_negative_override ON app.stock_transaction (org_id, recorded_at) WHERE negative_override;
ALTER TABLE app.stock_transaction ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.stock_transaction FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.stock_transaction AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.stock_transaction FROM PUBLIC;
GRANT SELECT, INSERT ON app.stock_transaction TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.stock_transaction FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.stock_transaction FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.stock_transaction FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- D5 / D11 / A8 at the database floor (WW001, labelled; the service checks first and answers 409): the bin is an ACTIVE
-- bin; a reversal reverses a row of the same part and bin that is not itself a reversal, with the opposite sign; a return
-- names an issue of the same part. Runs as the caller (ww_app sees its own organization's rows only).
CREATE FUNCTION app.tg_stock_transaction_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  b_kind text;
  b_status text;
  o_kind text;
  o_part uuid;
  o_bin uuid;
  o_qty numeric;
  o_reverses uuid;
BEGIN
  SELECT l.kind, l.status INTO b_kind, b_status FROM app.stock_location l WHERE l.org_id = NEW.org_id AND l.id = NEW.bin_id;
  -- a missing bin is the key's error (23503)
  IF FOUND AND (b_kind <> 'bin' OR b_status <> 'active') THEN
    RAISE EXCEPTION 'stock transaction %: stock is held in an active bin', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_bin';
  END IF;
  IF NEW.reverses_transaction_id IS NOT NULL THEN
    SELECT t.part_id, t.bin_id, t.quantity_base, t.reverses_transaction_id INTO o_part, o_bin, o_qty, o_reverses
      FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.reverses_transaction_id;
    IF FOUND AND (o_reverses IS NOT NULL OR o_part <> NEW.part_id OR o_bin <> NEW.bin_id OR sign(o_qty) = sign(NEW.quantity_base)) THEN
      RAISE EXCEPTION 'stock transaction %: a reversal undoes a non-reversal row of the same part and bin', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_reversal';
    END IF;
  END IF;
  IF NEW.return_of_transaction_id IS NOT NULL THEN
    SELECT t.kind, t.part_id INTO o_kind, o_part
      FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.return_of_transaction_id;
    IF FOUND AND (o_kind <> 'issue' OR o_part <> NEW.part_id) THEN
      RAISE EXCEPTION 'stock transaction %: a return names an issue of the same part', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_return';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_stock_transaction_check BEFORE INSERT ON app.stock_transaction
  FOR EACH ROW EXECUTE FUNCTION app.tg_stock_transaction_check();

-- ---------------------------------------------------------------- 11. stock_balance (projection of the ledger, D5)
CREATE TABLE app.stock_balance (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  bin_id uuid NOT NULL,
  on_hand numeric(18,4) DEFAULT 0 NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.stock_balance ADD CONSTRAINT pk_stock_balance PRIMARY KEY (org_id, id);
-- one balance per part and bin: the ON CONFLICT target of tg_stock_balance_apply
ALTER TABLE app.stock_balance ADD CONSTRAINT uq_stock_balance_part_bin UNIQUE (org_id, part_id, bin_id);
ALTER TABLE app.stock_balance ADD CONSTRAINT fk_stock_balance_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.stock_balance ADD CONSTRAINT fk_stock_balance_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.stock_balance ADD CONSTRAINT fk_stock_balance_bin_id FOREIGN KEY (org_id, bin_id) REFERENCES app.stock_location (org_id, id);
-- stock by bin (a location close lists the parts still held; a storeroom's stock)
CREATE INDEX ix_stock_balance_bin_id ON app.stock_balance (org_id, bin_id);
ALTER TABLE app.stock_balance ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.stock_balance FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.stock_balance AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
-- the definer function runs as ww_owner; FORCE RLS applies to the owner too, so it writes the CURRENT organization only
CREATE POLICY ww_owner_balance ON app.stock_balance AS PERMISSIVE FOR ALL TO ww_owner USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.stock_balance FROM PUBLIC;
GRANT SELECT ON app.stock_balance TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.stock_balance FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.stock_balance FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.stock_balance FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.stock_balance FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'bin_id', 'created_at', 'created_by');

-- D5 (I-2): every ledger row moves the balance of its part and bin in the same transaction (the upsert takes the row lock,
-- so two concurrent posts serialize on it). Below zero without a negative override: WW010 'insufficient_stock' and the
-- whole insert rolls back. SECURITY DEFINER (ww_owner, the migration role) so ww_app needs no write grant on the
-- projection; search_path pinned; it sets no setting and inherits app.org_id, so ww_owner_balance admits only NEW.org_id.
CREATE FUNCTION app.tg_stock_balance_apply() RETURNS trigger
  LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, app, pg_temp AS $$
DECLARE new_on_hand numeric(18,4);
BEGIN
  INSERT INTO app.stock_balance AS b (org_id, id, part_id, bin_id, on_hand, created_by, updated_by)
  VALUES (NEW.org_id, uuidv7(), NEW.part_id, NEW.bin_id, NEW.quantity_base, NEW.actor_user_id, NEW.actor_user_id)
  ON CONFLICT (org_id, part_id, bin_id) DO UPDATE
    SET on_hand = b.on_hand + EXCLUDED.on_hand, row_version = b.row_version + 1, updated_by = EXCLUDED.updated_by
  RETURNING b.on_hand INTO new_on_hand;
  IF new_on_hand < 0 AND NOT NEW.negative_override THEN
    RAISE EXCEPTION 'insufficient_stock'
      USING ERRCODE = 'WW010', CONSTRAINT = 'ck_stock_balance_on_hand',
            DETAIL = format('part %s, bin %s: on hand would be %s', NEW.part_id, NEW.bin_id, new_on_hand);
  END IF;
  RETURN NULL;
END $$;
REVOKE ALL ON FUNCTION app.tg_stock_balance_apply() FROM PUBLIC;
CREATE TRIGGER tg_stock_balance_apply AFTER INSERT ON app.stock_transaction
  FOR EACH ROW EXECUTE FUNCTION app.tg_stock_balance_apply();

-- ---------------------------------------------------------------- 12. stock_reservation (table only in R1; logic R2, D10)
CREATE TABLE app.stock_reservation (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  storeroom_id uuid NOT NULL,
  work_order_part_line_id uuid,
  pm_part_line_id uuid,
  quantity numeric(18,4) CHECK (quantity > 0) NOT NULL,
  fulfilled_quantity numeric(18,4) DEFAULT 0 CHECK (fulfilled_quantity >= 0) NOT NULL,
  backorder_quantity numeric(18,4) DEFAULT 0 CHECK (backorder_quantity >= 0) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','fulfilled','released','flagged_aged')) NOT NULL,
  released_reason text CHECK (released_reason IS NULL OR char_length(btrim(released_reason)) BETWEEN 3 AND 500),
  state_changed_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.stock_reservation ADD CONSTRAINT pk_stock_reservation PRIMARY KEY (org_id, id);
ALTER TABLE app.stock_reservation ADD CONSTRAINT ck_stock_reservation_fulfilled CHECK (fulfilled_quantity <= quantity);
-- a release reason belongs to a released reservation
ALTER TABLE app.stock_reservation ADD CONSTRAINT ck_stock_reservation_released CHECK (released_reason IS NULL OR state = 'released');
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_storeroom_id FOREIGN KEY (org_id, storeroom_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_work_order_part_line_id FOREIGN KEY (org_id, work_order_part_line_id) REFERENCES app.work_order_part_line (org_id, id);
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_pm_part_line_id FOREIGN KEY (org_id, pm_part_line_id) REFERENCES app.pm_part_line (org_id, id);
-- available = on hand - active reservations, per part and storeroom
CREATE INDEX ix_stock_reservation_part_storeroom ON app.stock_reservation (org_id, part_id, storeroom_id) WHERE state IN ('active','flagged_aged');
CREATE INDEX ix_stock_reservation_part_id ON app.stock_reservation (org_id, part_id);
CREATE INDEX ix_stock_reservation_storeroom_id ON app.stock_reservation (org_id, storeroom_id);
CREATE INDEX ix_stock_reservation_work_order_part_line_id ON app.stock_reservation (org_id, work_order_part_line_id) WHERE work_order_part_line_id IS NOT NULL;
CREATE INDEX ix_stock_reservation_pm_part_line_id ON app.stock_reservation (org_id, pm_part_line_id) WHERE pm_part_line_id IS NOT NULL;
-- the aging sweep (R2)
CREATE INDEX ix_stock_reservation_state ON app.stock_reservation (org_id, state, state_changed_at);
ALTER TABLE app.stock_reservation ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.stock_reservation FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.stock_reservation AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.stock_reservation FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.stock_reservation TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.stock_reservation FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.stock_reservation FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.stock_reservation FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.stock_reservation FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'storeroom_id', 'work_order_part_line_id', 'pm_part_line_id', 'created_at', 'created_by');
