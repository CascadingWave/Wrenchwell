-- M290 (Run 16 round R2, INV-25; Functional Spec R2 sections 3.2, 8 and 10; Addendum RE6, RE8; F1800 numbering, F1811 PO line check).
-- Additive only: M001-M289 are not edited; one new, empty table. The spec's M291 (renumbered dense after R1, RE8).
-- app.vendor_invoice_line: one line of a vendor invoice (kind goods, freight, tax or other; amount in USD, >= 0; quantity information only).
-- Written in the transaction that records the invoice (amount-only form: one goods line, plus one tax line when tax is given; rc_R2 RC5).
-- line_no unique per invoice (uq_vendor_invoice_line_no). purchase_order_line_id (optional) must be a line of the invoice's purchase order
-- (tg_b_vendor_invoice_line_insert, WW001 ck_vendor_invoice_line_order_line; F1811: the database refuses a line of another PO whatever the
-- service sent). A line is never added to a voided invoice (WW001 ck_vendor_invoice_line_invoice_voided).
-- Immutable: never updated, deleted or truncated by any role (tg_reject_update WW001, tg_reject_delete WW002, tg_reject_truncate);
-- ww_app holds SELECT and INSERT only. created_at is the DB clock (now() at insert, whatever the caller sent).
-- Retention: record type vendor_invoice_line (system-seed.json), module purchasing, follows vendor_invoice through vendor_invoice_id, purge
-- false (RS3).
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id.
-- No SECURITY DEFINER function is added (the insert trigger runs as the caller, inside the caller's organization under RLS).
-- Applied once through the EF migration history (a plain CREATE TABLE, so the schema-doc generator reads it); a second bootstrap finds M290
-- in the history and runs nothing.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.vendor_invoice and app.purchase_order_line
-- for an instant.

CREATE TABLE app.vendor_invoice_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  vendor_invoice_id uuid NOT NULL,
  line_no integer CHECK (line_no >= 1) NOT NULL,
  kind text CHECK (kind IN ('goods','freight','tax','other')) NOT NULL,
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  purchase_order_line_id uuid,
  quantity numeric(18,4) CHECK (quantity IS NULL OR quantity > 0),
  amount_usd numeric(14,2) CHECK (amount_usd >= 0) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.vendor_invoice_line ADD CONSTRAINT pk_vendor_invoice_line PRIMARY KEY (org_id, id);
-- one line number per invoice (also serves the invoice FK and the lines-of-an-invoice read)
ALTER TABLE app.vendor_invoice_line ADD CONSTRAINT uq_vendor_invoice_line_no UNIQUE (org_id, vendor_invoice_id, line_no);
ALTER TABLE app.vendor_invoice_line ADD CONSTRAINT fk_vendor_invoice_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.vendor_invoice_line ADD CONSTRAINT fk_vendor_invoice_line_vendor_invoice_id FOREIGN KEY (org_id, vendor_invoice_id) REFERENCES app.vendor_invoice (org_id, id);
ALTER TABLE app.vendor_invoice_line ADD CONSTRAINT fk_vendor_invoice_line_purchase_order_line_id FOREIGN KEY (org_id, purchase_order_line_id) REFERENCES app.purchase_order_line (org_id, id);
CREATE INDEX ix_vendor_invoice_line_purchase_order_line_id ON app.vendor_invoice_line (org_id, purchase_order_line_id) WHERE purchase_order_line_id IS NOT NULL;
ALTER TABLE app.vendor_invoice_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.vendor_invoice_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.vendor_invoice_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.vendor_invoice_line FROM PUBLIC;
GRANT SELECT, INSERT ON app.vendor_invoice_line TO ww_app; -- immutable: no UPDATE and no DELETE for the app role

-- insert: the DB clock for created_at; never on a voided invoice; a PO line must be a line of the invoice's PO (F1811). An invoice the
-- caller cannot see is left to the FK (23503).
CREATE FUNCTION app.tg_vendor_invoice_line_insert() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE inv_po uuid; inv_state text;
BEGIN
  NEW.created_at := now();
  SELECT i.purchase_order_id, i.state INTO inv_po, inv_state FROM app.vendor_invoice i WHERE i.org_id = NEW.org_id AND i.id = NEW.vendor_invoice_id;
  IF inv_state = 'voided' THEN
    RAISE EXCEPTION 'vendor invoice line %: the invoice is voided', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_line_invoice_voided';
  END IF;
  IF NEW.purchase_order_line_id IS NOT NULL AND (inv_po IS NULL OR NOT EXISTS (
      SELECT 1 FROM app.purchase_order_line l
       WHERE l.org_id = NEW.org_id AND l.id = NEW.purchase_order_line_id AND l.purchase_order_id = inv_po)) THEN
    RAISE EXCEPTION 'vendor invoice line %: the purchase order line is not a line of the invoice''s purchase order', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_vendor_invoice_line_order_line';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_b_vendor_invoice_line_insert BEFORE INSERT ON app.vendor_invoice_line FOR EACH ROW EXECUTE FUNCTION app.tg_vendor_invoice_line_insert();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.vendor_invoice_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.vendor_invoice_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.vendor_invoice_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
