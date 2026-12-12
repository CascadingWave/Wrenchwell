-- M093 (Run 9 round R2, part E: PEN-18 pack transaction types over the existing ledger; Functional Spec Pack enablement R2 sections 2.5, 3.5,
-- 8; Addendum D22, D30). Additive only: M001-M092 are not edited; one existing function is replaced in place (CREATE OR REPLACE, same name,
-- same signature, same owner and grants: the M067 pattern).
-- 1. app.pack_transaction_type: a pack's named stock transaction (for example "Add to appliance"), mapped onto one built-in base kind
--    (receive, issue, return, scrap, adjust) and a target (bin, asset). Tenant reference data materialized when the organization switches
--    the pack on; code immutable; an adjust base always requires a reason.
-- 2. app.stock_transaction.pack_transaction_type_id (nullable; foreign key carrying org_id): the type of a typed row. The eight-kind CHECK
--    and the sign rule (ck_stock_transaction_sign) are NOT changed (D22).
-- 3. app.tg_stock_transaction_check gains the typed rules: the kind equals the type's base kind, the asset is named when the type targets
--    an asset, a reason when the type requires one, and a reversal carries the type of the row it reverses (ck_stock_transaction_pack_reversal).
-- Locks: one new, empty table; ALTER TABLE ADD COLUMN (nullable, no rewrite) and a foreign key on app.stock_transaction (every existing
-- row is null); CREATE OR REPLACE FUNCTION takes no table lock.

-- ---------------------------------------------------------------- 1. pack_transaction_type
CREATE TABLE app.pack_transaction_type (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_code text CHECK (pack_code ~ '^[a-z][a-z0-9_]{1,59}$') NOT NULL,
  code text CHECK (code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 200) NOT NULL,
  base_kind text CHECK (base_kind IN ('receive','issue','return','scrap','adjust')) NOT NULL,
  target_kind text CHECK (target_kind IN ('bin','asset')) NOT NULL,
  requires_reason boolean DEFAULT true NOT NULL,
  reversal_allowed boolean DEFAULT false NOT NULL,
  reversal_verb text DEFAULT 'adjust' CHECK (reversal_verb IN ('adjust')) NOT NULL,
  allow_import boolean DEFAULT false NOT NULL,
  active boolean DEFAULT true NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pack_transaction_type ADD CONSTRAINT pk_pack_transaction_type PRIMARY KEY (org_id, id);
ALTER TABLE app.pack_transaction_type ADD CONSTRAINT uq_pack_transaction_type_code UNIQUE (org_id, code);
-- an adjustment always says why
ALTER TABLE app.pack_transaction_type ADD CONSTRAINT ck_pack_transaction_type_adjust_reason CHECK (base_kind <> 'adjust' OR requires_reason);
ALTER TABLE app.pack_transaction_type ADD CONSTRAINT fk_pack_transaction_type_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pack_transaction_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pack_transaction_type FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pack_transaction_type AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pack_transaction_type FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pack_transaction_type TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pack_transaction_type FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pack_transaction_type FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pack_transaction_type FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pack_transaction_type FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pack_code', 'code', 'base_kind', 'target_kind', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. the ledger link
ALTER TABLE app.stock_transaction ADD COLUMN pack_transaction_type_id uuid;
ALTER TABLE app.stock_transaction ADD CONSTRAINT fk_stock_transaction_pack_transaction_type_id FOREIGN KEY (org_id, pack_transaction_type_id) REFERENCES app.pack_transaction_type (org_id, id);
CREATE INDEX ix_stock_transaction_pack_transaction_type_id ON app.stock_transaction (org_id, pack_transaction_type_id) WHERE pack_transaction_type_id IS NOT NULL;

-- ---------------------------------------------------------------- 3. the ledger row check (typed rows)
CREATE OR REPLACE FUNCTION app.tg_stock_transaction_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  b_kind text;
  b_status text;
  o_kind text;
  o_part uuid;
  o_bin uuid;
  o_qty numeric;
  o_reverses uuid;
  o_type uuid;
  reversed numeric;
  pt_base text;
  pt_target text;
  pt_reason boolean;
BEGIN
  -- FOR SHARE: a concurrent bin close (row FOR UPDATE) and this movement serialize
  SELECT l.kind, l.status INTO b_kind, b_status FROM app.stock_location l WHERE l.org_id = NEW.org_id AND l.id = NEW.bin_id FOR SHARE;
  -- a missing bin is the key's error (23503)
  IF FOUND AND (b_kind <> 'bin' OR b_status <> 'active') THEN
    RAISE EXCEPTION 'stock transaction %: stock is held in an active bin', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_bin';
  END IF;
  IF NEW.reverses_transaction_id IS NOT NULL THEN
    SELECT t.part_id, t.bin_id, t.quantity_base, t.reverses_transaction_id, t.pack_transaction_type_id INTO o_part, o_bin, o_qty, o_reverses, o_type
      FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.reverses_transaction_id;
    -- M093 (PEN-18): the reversal of a pack-typed row carries the same type id (and an untyped row's reversal none)
    IF FOUND AND o_type IS DISTINCT FROM NEW.pack_transaction_type_id THEN
      RAISE EXCEPTION 'stock transaction %: a reversal carries the transaction type of the row it reverses', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_pack_reversal';
    END IF;
    IF FOUND AND (o_reverses IS NOT NULL OR o_part <> NEW.part_id OR o_bin <> NEW.bin_id OR sign(o_qty) = sign(NEW.quantity_base)) THEN
      RAISE EXCEPTION 'stock transaction %: a reversal undoes a non-reversal row of the same part and bin', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_reversal';
    END IF;
    IF FOUND THEN
      SELECT coalesce(sum(t.quantity_base), 0) INTO reversed
        FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.reverses_transaction_id = NEW.reverses_transaction_id;
      -- the reversals together never undo more than the row itself
      IF abs(reversed + NEW.quantity_base) > abs(o_qty) THEN
        RAISE EXCEPTION 'stock transaction %: the row is already reversed', NEW.id
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_reversal_remaining';
      END IF;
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
  -- M093 (PEN-18, D22): a pack-typed row (not a reversal) has the type's base kind, names the asset when the type targets one, and a
  -- reason when the type requires one; the kind CHECK and the sign rule are unchanged
  IF NEW.pack_transaction_type_id IS NOT NULL AND NEW.reverses_transaction_id IS NULL THEN
    SELECT p.base_kind, p.target_kind, p.requires_reason INTO pt_base, pt_target, pt_reason
      FROM app.pack_transaction_type p WHERE p.org_id = NEW.org_id AND p.id = NEW.pack_transaction_type_id;
    -- a missing type is the key's error (23503)
    IF FOUND AND NEW.kind <> pt_base THEN
      RAISE EXCEPTION 'stock transaction %: a % row cannot carry a % transaction type', NEW.id, NEW.kind, pt_base
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_pack_kind';
    END IF;
    IF FOUND AND pt_target = 'asset' AND NEW.asset_id IS NULL THEN
      RAISE EXCEPTION 'stock transaction %: the transaction type names an asset', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_pack_asset';
    END IF;
    IF FOUND AND pt_reason AND NEW.reason_text IS NULL AND NEW.reason_code_id IS NULL THEN
      RAISE EXCEPTION 'stock transaction %: the transaction type needs a reason', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_pack_reason';
    END IF;
  END IF;
  RETURN NEW;
END $$;
