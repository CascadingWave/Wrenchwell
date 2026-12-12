-- M248 (Run 14 round R6, qualification status history; Functional Spec Refrigerant R6 sections 1.1 item 2, 2.1 (M272), 2.2, 2.6 and 4.1;
-- REF-59, REF-60; Addendum RR23, RC16). The spec's proposed number M272 is taken as M248 (RC16). Additive only: M001-M130 and M200-M247
-- are not edited; one new, empty table.
-- app.qualification_status_history: one row per status-relevant act on a qualification (added, updated, suspended, reinstated, revoked,
-- backfilled by M249), written by the qualification service in the same transaction as the qualification change and its audit row. The
-- performer stamp reads it as at a date: the latest row with effective_on on or before the record's site-local date, ties by seq.
-- Append-only: never edited or deleted by any role (tg_a_qualification_status_history_frozen, platform.tg_reject_update_delete WW001, owner
-- too; tg_reject_truncate); ww_app holds SELECT and INSERT only. A disclosed fork from spec 2.2: the spec names tg_reject_delete plus
-- platform.tg_immutable on every column and no row_version; the R3-R5 append-only pattern (one trigger refusing UPDATE and DELETE) is used
-- instead (stronger: no column list to keep in step), and the standard audit columns (created_*, updated_*, row_version) are kept as on
-- every tenant table (PDM section 2; they never change since the row never changes).
-- Columns (spec 2.2): seq (identity, the order within equal effective_on); qualification_id, user_id (the holder, denormalised for the
-- as-at read) and qualification_type_id; change_kind; status (valid, suspended, revoked: expiry is computed from expires_on, never stored
-- here); certificate_number, issuer, issued_on, expires_on AS THEY WERE from this row on; effective_on (the first site-local day the row
-- applies, from the start of that day, Q-R6-1); reason; recorded_at (the DB clock, set by tg_qualification_status_history_stamp whatever
-- the client sent); recorded_by (the person; null only for a backfilled row).
-- CHECKs: change_kind and status lists; ck_qualification_status_history_kind_status (added and reinstated are valid, suspended is
-- suspended, revoked is revoked, updated is valid or suspended, backfilled is valid or revoked); ck_qualification_status_history_recorded_by
-- (backfilled exactly when recorded_by is null); ck_qualification_status_history_reason (null or 1 to 500 trimmed; 10 to 500 trimmed for
-- suspended, reinstated and revoked); ck_qualification_status_history_range (expires_on not before issued_on, as ck_qualification_range).
-- Developer decision F1452: "effective_on not in the future" and "a back-dated row needs a reason (10 to 500)" are SERVICE rules, not
-- CHECKs. Both compare effective_on with the site-local today, and every such rule reads the request (application) clock, as the R5 sign
-- checks do; the database clock differs from the application clock in every test world (scenario year = real year + 1), so a CHECK on
-- recorded_at would refuse every suspend, reinstate and revoke (not_future) or judge back-dating against the wrong day. recorded_at stays
-- the DB clock (the legal "entered at" instant shown beside effective_on).
-- Integrity (tg_qualification_status_history_stamp, BEFORE INSERT): recorded_at := now(); user_id and qualification_type_id equal the
-- qualification's (23514 ck_qualification_status_history_holder); a qualification not visible (another organization, K520) is left to the
-- policy and the FK.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id. No
-- unique key besides the PK (seq is an identity).
-- Retention: record type qualification_status_history (system-seed.json), module identity, follows qualification through
-- qualification_id, not regulated, purge false (spec 2.2). The FK to app.qualification means a qualification with history cannot be hard
-- deleted (conservative: qualifications are retention-governed and never hard deleted in practice).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.qualification_status_history (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  seq bigint GENERATED ALWAYS AS IDENTITY NOT NULL,
  qualification_id uuid NOT NULL,
  user_id uuid NOT NULL,
  qualification_type_id uuid NOT NULL,
  change_kind text CHECK (change_kind IN ('added','updated','suspended','reinstated','revoked','backfilled')) NOT NULL,
  status text CHECK (status IN ('valid','suspended','revoked')) NOT NULL,
  certificate_number text CHECK (certificate_number IS NULL OR char_length(certificate_number) BETWEEN 1 AND 100),
  issuer text CHECK (issuer IS NULL OR char_length(issuer) BETWEEN 1 AND 200),
  issued_on date,
  expires_on date,
  effective_on date NOT NULL,
  reason text,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  recorded_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT pk_qualification_status_history PRIMARY KEY (org_id, id);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT ck_qualification_status_history_kind_status CHECK (
  (change_kind IN ('added','reinstated') AND status = 'valid')
  OR (change_kind = 'suspended' AND status = 'suspended')
  OR (change_kind = 'revoked' AND status = 'revoked')
  OR (change_kind = 'updated' AND status IN ('valid','suspended'))
  OR (change_kind = 'backfilled' AND status IN ('valid','revoked')));
ALTER TABLE app.qualification_status_history ADD CONSTRAINT ck_qualification_status_history_recorded_by CHECK ((change_kind = 'backfilled') = (recorded_by IS NULL));
ALTER TABLE app.qualification_status_history ADD CONSTRAINT ck_qualification_status_history_reason CHECK (
  (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500)
  AND (change_kind NOT IN ('suspended','reinstated','revoked') OR coalesce(char_length(btrim(reason)), 0) BETWEEN 10 AND 500));
ALTER TABLE app.qualification_status_history ADD CONSTRAINT ck_qualification_status_history_range CHECK (
  expires_on IS NULL OR issued_on IS NULL OR expires_on >= issued_on);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT fk_qualification_status_history_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT fk_qualification_status_history_qualification_id FOREIGN KEY (org_id, qualification_id) REFERENCES app.qualification (org_id, id);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT fk_qualification_status_history_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT fk_qualification_status_history_qualification_type_id FOREIGN KEY (org_id, qualification_type_id) REFERENCES app.qualification_type (org_id, id);
ALTER TABLE app.qualification_status_history ADD CONSTRAINT fk_qualification_status_history_recorded_by FOREIGN KEY (org_id, recorded_by) REFERENCES app.app_user (org_id, id);
-- the history of one qualification in order (also the qualification key's index)
CREATE INDEX ix_qualification_status_history_qualification ON app.qualification_status_history (org_id, qualification_id, effective_on, seq);
-- the as-at read of a person (also the holder key's index)
CREATE INDEX ix_qualification_status_history_user ON app.qualification_status_history (org_id, user_id, effective_on, seq);
CREATE INDEX ix_qualification_status_history_qualification_type_id ON app.qualification_status_history (org_id, qualification_type_id);
CREATE INDEX ix_qualification_status_history_recorded_by ON app.qualification_status_history (org_id, recorded_by) WHERE recorded_by IS NOT NULL;
ALTER TABLE app.qualification_status_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.qualification_status_history FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.qualification_status_history AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.qualification_status_history FROM PUBLIC;
GRANT SELECT, INSERT ON app.qualification_status_history TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the database clock, and the holder and type of the qualification (23514); an invisible qualification is left to the policy and the FK
CREATE FUNCTION app.tg_qualification_status_history_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  q_user uuid;
  q_type uuid;
BEGIN
  NEW.recorded_at := now();
  SELECT q.user_id, q.qualification_type_id INTO q_user, q_type FROM app.qualification q WHERE q.org_id = NEW.org_id AND q.id = NEW.qualification_id;
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  IF q_user IS DISTINCT FROM NEW.user_id OR q_type IS DISTINCT FROM NEW.qualification_type_id THEN
    RAISE EXCEPTION 'qualification status history %: holder or type differs from qualification %', NEW.id, NEW.qualification_id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_qualification_status_history_holder';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_qualification_status_history_stamp BEFORE INSERT ON app.qualification_status_history
  FOR EACH ROW EXECUTE FUNCTION app.tg_qualification_status_history_stamp();
-- a stored row is never edited or deleted, by any role
CREATE TRIGGER tg_a_qualification_status_history_frozen BEFORE UPDATE OR DELETE ON app.qualification_status_history FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.qualification_status_history FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
