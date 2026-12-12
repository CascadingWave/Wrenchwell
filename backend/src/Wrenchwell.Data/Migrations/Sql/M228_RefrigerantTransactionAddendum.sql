-- M228 (Run 14 round R2, contractor documentation of a refrigerant transaction; Functional Spec Refrigerant R2 sections 2.3 and 3.3; REF-11;
-- Addendum RR5, RC10, RC16; rulings F1322, F1348). The spec's proposed number M233 is taken as M228 (RC16). Additive only.
-- app.refrigerant_transaction_addendum: one row per documentation event on a transaction, so the transaction row stays immutable (REF-11:
-- "added after posting is an addendum row, never an update"). Never edited or deleted by any role (tg_a_refrigerant_transaction_addendum_frozen,
-- platform.tg_reject_update_delete WW001, owner too, the M226 pattern and F1315; tg_reject_truncate). A corrected documentation is a new row
-- naming supersedes_id (an earlier addendum of the same transaction and kind); a row has one successor at most
-- (ux_refrigerant_transaction_addendum_supersedes). The documentation state is DERIVED, never stored: complete when the head (no successor)
-- contractor_documentation row exists (its six fields are present by ck_refrigerant_transaction_addendum_doc).
-- Names (F1322, R1 names win): the transaction must be a source = 'contractor' row (the spec's service_by is R1's source); actor_kind is
-- 'human' (the spec's 'user' is R1's human); the technician as stated on the document is performer_name (the spec's
-- contractor_technician_name; R1's name for the person). No other stamp column: the document states a contractor's technician, not one of
-- the owner's staff (spec section 13, R6). recorded_by is created_by (the person who recorded it; the cylinder event uses created_by too).
-- Time: occurred_at is the person's value; recorded_at is the DB clock set by tg_refrigerant_transaction_addendum_stamp whatever the client
-- sent; received_on is the site-local date the documentation was received.
-- tg_refrigerant_transaction_addendum_check (BEFORE INSERT, 23514 ck_refrigerant_transaction_addendum_transaction): the transaction is a
-- contractor row, not a reversal, of the same site; a superseded row belongs to the same transaction and kind
-- (ck_refrigerant_transaction_addendum_supersedes). A row of another organization than the context is left to the policy (42501, K520);
-- a missing transaction or addendum is left to the FK (23503).
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK (the client may send the id), FORCE RLS ww_tenant_isolation, SELECT and INSERT only
-- for ww_app, standard audit columns, an index on every FK. Retention: record type refrigerant_transaction_addendum (system-seed.json), module
-- refrigerant, follows refrigerant_transaction through transaction_id, purge false, regulated (F1348); periods are REF-64 (R6).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.refrigerant_transaction_addendum (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  transaction_id uuid NOT NULL,
  kind text CHECK (kind IN ('contractor_documentation','note')) NOT NULL,
  contractor_company text CHECK (contractor_company IS NULL OR (char_length(btrim(contractor_company)) BETWEEN 1 AND 200 AND char_length(contractor_company) <= 200)),
  performer_name text CHECK (performer_name IS NULL OR (char_length(btrim(performer_name)) BETWEEN 3 AND 200 AND char_length(performer_name) <= 200)),
  certification_type text CHECK (certification_type IS NULL OR (char_length(btrim(certification_type)) BETWEEN 1 AND 100 AND char_length(certification_type) <= 100)),
  certification_number text CHECK (certification_number IS NULL OR (char_length(btrim(certification_number)) BETWEEN 1 AND 100 AND char_length(certification_number) <= 100)),
  document_id uuid,
  received_on date,
  note text CHECK (note IS NULL OR (char_length(btrim(note)) BETWEEN 3 AND 1000 AND char_length(note) <= 1000)),
  supersedes_id uuid,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  actor_kind text DEFAULT 'human' CHECK (actor_kind = 'human') NOT NULL,
  operation_key text CHECK (operation_key IS NULL OR char_length(operation_key) BETWEEN 8 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT pk_refrigerant_transaction_addendum PRIMARY KEY (org_id, id);
-- REF-11: a documentation row carries the six fields as stated on the document; a note row carries its note
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT ck_refrigerant_transaction_addendum_doc CHECK (
  kind <> 'contractor_documentation'
  OR (contractor_company IS NOT NULL AND performer_name IS NOT NULL AND certification_type IS NOT NULL AND certification_number IS NOT NULL
      AND document_id IS NOT NULL AND received_on IS NOT NULL));
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT ck_refrigerant_transaction_addendum_note CHECK (
  kind <> 'note' OR note IS NOT NULL);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT ck_refrigerant_transaction_addendum_not_self CHECK (
  supersedes_id IS NULL OR supersedes_id <> id);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT fk_refrigerant_transaction_addendum_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT fk_refrigerant_transaction_addendum_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT fk_refrigerant_transaction_addendum_transaction_id FOREIGN KEY (org_id, transaction_id) REFERENCES app.refrigerant_transaction (org_id, id);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT fk_refrigerant_transaction_addendum_document_id FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.refrigerant_transaction_addendum ADD CONSTRAINT fk_refrigerant_transaction_addendum_supersedes_id FOREIGN KEY (org_id, supersedes_id) REFERENCES app.refrigerant_transaction_addendum (org_id, id);
-- RR28: one row per client operation; a row has one successor at most (also the supersedes key's index)
CREATE UNIQUE INDEX ux_refrigerant_transaction_addendum_operation ON app.refrigerant_transaction_addendum (org_id, operation_key) WHERE operation_key IS NOT NULL;
CREATE UNIQUE INDEX ux_refrigerant_transaction_addendum_supersedes ON app.refrigerant_transaction_addendum (org_id, supersedes_id) WHERE supersedes_id IS NOT NULL;
-- the transaction's documentation in order (also the transaction key's index)
CREATE INDEX ix_refrigerant_transaction_addendum_transaction ON app.refrigerant_transaction_addendum (org_id, transaction_id, recorded_at);
CREATE INDEX ix_refrigerant_transaction_addendum_site_id ON app.refrigerant_transaction_addendum (org_id, site_id);
CREATE INDEX ix_refrigerant_transaction_addendum_document_id ON app.refrigerant_transaction_addendum (org_id, document_id) WHERE document_id IS NOT NULL;
ALTER TABLE app.refrigerant_transaction_addendum ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.refrigerant_transaction_addendum FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.refrigerant_transaction_addendum AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.refrigerant_transaction_addendum FROM PUBLIC;
GRANT SELECT, INSERT ON app.refrigerant_transaction_addendum TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the DB clock, whatever the client sent
CREATE FUNCTION app.tg_refrigerant_transaction_addendum_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  NEW.recorded_at := now();
  RETURN NEW;
END $$;

-- the transaction is a contractor row, not a reversal, of the same site; a superseded row is of the same transaction and kind (23514)
CREATE FUNCTION app.tg_refrigerant_transaction_addendum_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  t app.refrigerant_transaction%ROWTYPE;
  a app.refrigerant_transaction_addendum%ROWTYPE;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  SELECT * INTO t FROM app.refrigerant_transaction x WHERE x.org_id = NEW.org_id AND x.id = NEW.transaction_id;
  IF FOUND THEN
    IF t.source <> 'contractor' OR t.reverses_id IS NOT NULL OR t.site_id <> NEW.site_id THEN
      RAISE EXCEPTION 'refrigerant transaction addendum %: % is not a contractor row of site % that is not a reversal', NEW.id, NEW.transaction_id, NEW.site_id
        USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_addendum_transaction';
    END IF;
  END IF;
  IF NEW.supersedes_id IS NOT NULL THEN
    SELECT * INTO a FROM app.refrigerant_transaction_addendum x WHERE x.org_id = NEW.org_id AND x.id = NEW.supersedes_id;
    IF FOUND AND (a.transaction_id <> NEW.transaction_id OR a.kind <> NEW.kind) THEN
      RAISE EXCEPTION 'refrigerant transaction addendum %: % is not an addendum of the same transaction and kind', NEW.id, NEW.supersedes_id
        USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_addendum_supersedes';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_refrigerant_transaction_addendum_check BEFORE INSERT ON app.refrigerant_transaction_addendum FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_transaction_addendum_check();
CREATE TRIGGER tg_refrigerant_transaction_addendum_stamp BEFORE INSERT ON app.refrigerant_transaction_addendum FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_transaction_addendum_stamp();
-- a stored addendum is never edited or deleted, by any role (RR5)
CREATE TRIGGER tg_a_refrigerant_transaction_addendum_frozen BEFORE UPDATE OR DELETE ON app.refrigerant_transaction_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.refrigerant_transaction_addendum FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
