-- M289 (Run 16 round R2, INV-25, INV-25a, INV-25c; Functional Spec R2 sections 3.1, 8, 9 and 10; Addendum RE5, RE6, RE8; F1800 numbering,
-- F1811 vendor check). Additive only: M001-M288 are not edited; one new, empty table. The spec's M290 (renumbered dense after R1, RE8).
-- app.vendor_invoice: a vendor invoice recorded against a purchase order (information only: NO matching, NO payment, NO accounting entry, NO
-- stock or posted cost change, USD only; RE5, RE6). Never edited: a correction is void and re-record (rc_R2 RC3).
-- vendor_id is a snapshot of the PO's vendor and must equal it at insert (tg_b_vendor_invoice_insert, WW001 ck_vendor_invoice_vendor;
-- F1811: the database refuses an invoice whose vendor is not the PO's vendor, whatever the service sent; purchase_order.vendor_id is
-- immutable since M063, so the equality holds for the life of the row).
-- invoice_number_key (generated, lower(btrim(invoice_number))) is unique per organization and vendor among recorded invoices
-- (uq_vendor_invoice_number, partial: a voided number is free again; 23505 -> 409 on a concurrent duplicate, spec 9.2).
-- Totals: total_usd = goods_total_usd + other_total_usd + tax_total_usd (ck_vendor_invoice_totals), total > 0, goods, other and tax >= 0
-- (no credit notes or negative amounts, rc_R2 RC7). Tax is a line amount (RE6).
-- State: recorded -> voided only. Inserted as recorded (WW001 ck_vendor_invoice_insert_recorded). The void columns (voided_at, voided_by,
-- void_reason) are all null while recorded and all set when voided (ck_vendor_invoice_void). The rules trigger (tg_a_vendor_invoice_rules,
-- fires first) lets only state recorded -> voided with the void columns, file_object_id null -> value (once), and the row bookkeeping change:
--   WW001 ck_vendor_invoice_voided_final : any update of a voided row (a void is final; 409 invoice_already_voided)
--   WW001 ck_vendor_invoice_file_once    : a set file replaced or cleared (one document per invoice, RC6)
--   WW001 ck_vendor_invoice_frozen       : any other column changed (number, dates, totals, note, PO, vendor, idempotency key, created_*)
-- created_at (the legal recorded-at) and voided_at are the DB clock: created_at := now() at insert and voided_at := now() when the state
-- flips to voided, whatever the caller sent (no back-dated record or void).
-- idempotency_key unique per organization (uq_vendor_invoice_idempotency_key; the replay path, spec 9.1).
-- Never deleted (tg_reject_delete WW002, no DELETE grant), never truncated; id and org_id immutable, and the fixed columns besides
-- (tg_immutable_keys, WW003; the rules trigger fires first and names the WW001 constraint).
-- Retention: record type vendor_invoice (system-seed.json), module purchasing, follows purchase_order through purchase_order_id, purge false
-- (RS3). app.file_object.attached_to_type has no value CHECK (M003, SA-R16-4), so no file_object change is needed (the spec's M292 is void).
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, row_version, an index on
-- every FK leading with org_id. No SECURITY DEFINER function is added (the triggers run as the caller, inside the caller's organization
-- under RLS).
-- Applied once through the EF migration history (a plain CREATE TABLE, so the schema-doc generator reads it); a second bootstrap finds M289
-- in the history and runs nothing.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.purchase_order, app.vendor, app.file_object
-- and app.app_user for an instant.

CREATE TABLE app.vendor_invoice (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  purchase_order_id uuid NOT NULL,
  vendor_id uuid NOT NULL,
  invoice_number text CHECK (char_length(btrim(invoice_number)) BETWEEN 1 AND 60) NOT NULL,
  invoice_number_key text GENERATED ALWAYS AS (lower(btrim(invoice_number))) STORED NOT NULL,
  invoice_date date NOT NULL,
  received_on date,
  due_date date,
  goods_total_usd numeric(14,2) CHECK (goods_total_usd >= 0) NOT NULL,
  other_total_usd numeric(14,2) CHECK (other_total_usd >= 0) NOT NULL,
  tax_total_usd numeric(14,2) CHECK (tax_total_usd >= 0) NOT NULL,
  total_usd numeric(14,2) CHECK (total_usd > 0) NOT NULL,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  file_object_id uuid,
  state text DEFAULT 'recorded' CHECK (state IN ('recorded','voided')) NOT NULL,
  voided_at timestamptz,
  voided_by uuid,
  void_reason text CHECK (void_reason IS NULL OR char_length(btrim(void_reason)) BETWEEN 3 AND 300),
  idempotency_key text CHECK (char_length(idempotency_key) BETWEEN 1 AND 220) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT pk_vendor_invoice PRIMARY KEY (org_id, id);
-- the replay key (spec 9.1)
ALTER TABLE app.vendor_invoice ADD CONSTRAINT uq_vendor_invoice_idempotency_key UNIQUE (org_id, idempotency_key);
-- the total is the sum of its parts (always computed on the server, rc_R2 RC5; the database refuses a mismatch)
ALTER TABLE app.vendor_invoice ADD CONSTRAINT ck_vendor_invoice_totals CHECK (total_usd = goods_total_usd + other_total_usd + tax_total_usd);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT ck_vendor_invoice_received_on CHECK (received_on IS NULL OR received_on >= invoice_date);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT ck_vendor_invoice_due_date CHECK (due_date IS NULL OR due_date >= invoice_date);
-- the void columns: all null while recorded, all set when voided
ALTER TABLE app.vendor_invoice ADD CONSTRAINT ck_vendor_invoice_void CHECK (
  (state = 'recorded' AND voided_at IS NULL AND voided_by IS NULL AND void_reason IS NULL)
  OR (state = 'voided' AND voided_at IS NOT NULL AND voided_by IS NOT NULL AND void_reason IS NOT NULL));
ALTER TABLE app.vendor_invoice ADD CONSTRAINT fk_vendor_invoice_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT fk_vendor_invoice_purchase_order_id FOREIGN KEY (org_id, purchase_order_id) REFERENCES app.purchase_order (org_id, id);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT fk_vendor_invoice_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT fk_vendor_invoice_file_object_id FOREIGN KEY (org_id, file_object_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.vendor_invoice ADD CONSTRAINT fk_vendor_invoice_voided_by FOREIGN KEY (org_id, voided_by) REFERENCES app.app_user (org_id, id);
-- the vendor invoice number is unique per vendor among recorded invoices (a voided number is free again)
CREATE UNIQUE INDEX uq_vendor_invoice_number ON app.vendor_invoice (org_id, vendor_id, invoice_number_key) WHERE state = 'recorded';
-- the invoices of a PO (the PO section and status)
CREATE INDEX ix_vendor_invoice_purchase_order_id ON app.vendor_invoice (org_id, purchase_order_id);
-- the invoices of a vendor, latest first (the cross-order list)
CREATE INDEX ix_vendor_invoice_vendor_id ON app.vendor_invoice (org_id, vendor_id, invoice_date DESC);
CREATE INDEX ix_vendor_invoice_file_object_id ON app.vendor_invoice (org_id, file_object_id) WHERE file_object_id IS NOT NULL;
CREATE INDEX ix_vendor_invoice_voided_by ON app.vendor_invoice (org_id, voided_by) WHERE voided_by IS NOT NULL;
ALTER TABLE app.vendor_invoice ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.vendor_invoice FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.vendor_invoice AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.vendor_invoice FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.vendor_invoice TO ww_app; -- never deleted: no DELETE for the app role

-- insert: recorded only, the DB clock for created_at, and the vendor is the PO's vendor (F1811). Runs as the caller under RLS: a PO the
-- caller's organization cannot see counts as a mismatch.
CREATE FUNCTION app.tg_vendor_invoice_insert() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE po_vendor uuid;
BEGIN
  NEW.created_at := now();
  IF NEW.state IS DISTINCT FROM 'recorded' THEN
    RAISE EXCEPTION 'vendor invoice % is recorded first (a void is a later change)', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_insert_recorded';
  END IF;
  SELECT p.vendor_id INTO po_vendor FROM app.purchase_order p WHERE p.org_id = NEW.org_id AND p.id = NEW.purchase_order_id;
  IF po_vendor IS NULL OR po_vendor <> NEW.vendor_id THEN
    RAISE EXCEPTION 'vendor invoice %: the vendor is not the vendor of the purchase order', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_vendor';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_b_vendor_invoice_insert BEFORE INSERT ON app.vendor_invoice FOR EACH ROW EXECUTE FUNCTION app.tg_vendor_invoice_insert();

-- an invoice is never edited: only the void (once, final) and the document (once) are written, with the bookkeeping columns (WW001).
-- invoice_number_key is generated (not readable in a BEFORE trigger) and follows invoice_number, which is compared. Fires first.
CREATE FUNCTION app.tg_vendor_invoice_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['state','voided_at','voided_by','void_reason','file_object_id','invoice_number_key','updated_at','updated_by','row_version'];
BEGIN
  IF OLD.state = 'voided' THEN
    RAISE EXCEPTION 'vendor invoice % is voided (a void is final)', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_voided_final';
  END IF;
  IF OLD.file_object_id IS NOT NULL AND NEW.file_object_id IS DISTINCT FROM OLD.file_object_id THEN
    RAISE EXCEPTION 'vendor invoice % already has its document (one document per invoice; void and re-record)', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_file_once';
  END IF;
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'vendor invoice % is not edited (void and re-record)', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_frozen';
  END IF;
  -- the void is stamped on the DB clock (ck_vendor_invoice_void then requires voided_by and void_reason)
  IF NEW.state = 'voided' THEN
    NEW.voided_at := now();
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_vendor_invoice_rules BEFORE UPDATE ON app.vendor_invoice FOR EACH ROW EXECUTE FUNCTION app.tg_vendor_invoice_rules();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.vendor_invoice FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.vendor_invoice FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'purchase_order_id', 'vendor_id', 'invoice_number', 'invoice_date', 'goods_total_usd', 'other_total_usd', 'tax_total_usd', 'total_usd',
  'created_at', 'created_by');
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.vendor_invoice FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.vendor_invoice FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
