-- M294 (Run 18 round R1, E1c FX18-2; register F1955 as amended by F1974, RS secrets). Additive only: M001-M293 are not edited; one new,
-- empty table.
-- app.intake_link_qr_once: the link token of a link just created or rotated, SEALED with the Data Protection key ring (never plain), kept
-- for 10 minutes so the one GET /qr that follows can be answered by ANY API copy behind a load balancer (it was process memory, which a
-- second copy could not see). Taking it is one UPDATE that clears qr_token_sealed and stamps taken_at (RETURNING the sealed value), so
-- the QR is still served once; an expired or taken row answers 409 token_not_retrievable as before. A rotation clears the old link's row.
-- The link row itself is not touched, so its row_version (held by the administrator's screen) does not change when the QR is taken.
-- expires_at and taken_at are the DB clock (tg_a_intake_link_qr_once_stamp sets expires_at = now() + 10 minutes on insert, whatever the
-- caller sent; the take compares with now()). The Worker clears expired sealed values (UPDATE, no DELETE).
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id;
-- one row per link (unique (org_id, link_id)). ww_app holds SELECT, INSERT, UPDATE (no DELETE, no TRUNCATE); never deleted;
-- row_version bumped by tg_bump_row_version; link_id, org_id, id and created_at immutable. Left out of the tenant export (a credential,
-- ExportExclusions.SecretTables). Not retention-governed: the sealed value lives at most 10 minutes; the row keeps no personal data.
-- No SECURITY DEFINER function is added.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization and app.intake_link for an instant.

CREATE TABLE app.intake_link_qr_once (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  link_id uuid NOT NULL,
  qr_token_sealed bytea CHECK (qr_token_sealed IS NULL OR octet_length(qr_token_sealed) BETWEEN 1 AND 2000),
  expires_at timestamptz DEFAULT now() NOT NULL,
  taken_at timestamptz,
  row_version integer DEFAULT 1 NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL
);
ALTER TABLE app.intake_link_qr_once ADD CONSTRAINT pk_intake_link_qr_once PRIMARY KEY (org_id, id);
ALTER TABLE app.intake_link_qr_once ADD CONSTRAINT uq_intake_link_qr_once_link UNIQUE (org_id, link_id);
ALTER TABLE app.intake_link_qr_once ADD CONSTRAINT fk_intake_link_qr_once_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.intake_link_qr_once ADD CONSTRAINT fk_intake_link_qr_once_link FOREIGN KEY (org_id, link_id) REFERENCES app.intake_link (org_id, id);
ALTER TABLE app.intake_link_qr_once ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.intake_link_qr_once FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.intake_link_qr_once AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.intake_link_qr_once FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.intake_link_qr_once TO ww_app; -- no DELETE, no TRUNCATE

-- expires_at is the DB clock: ten minutes from the insert, whatever the caller sent
CREATE FUNCTION app.tg_intake_link_qr_once_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  NEW.expires_at := now() + interval '10 minutes';
  NEW.taken_at := NULL;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_intake_link_qr_once_stamp BEFORE INSERT ON app.intake_link_qr_once FOR EACH ROW EXECUTE FUNCTION app.tg_intake_link_qr_once_stamp();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.intake_link_qr_once FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.intake_link_qr_once FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.intake_link_qr_once FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.intake_link_qr_once FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('link_id', 'created_at', 'created_by');
