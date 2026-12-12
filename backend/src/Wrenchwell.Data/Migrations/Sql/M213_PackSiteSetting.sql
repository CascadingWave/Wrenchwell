-- M213 (Run 13 round R2, Pack B Fleet DVIR; Functional Spec Fleet R2 section 2; Addendum FL8 to FL13; rulings F1200, F1217, FLT-56-AC4).
-- Additive only: M001-M130 and M200-M212 are not edited.
-- app.pack_site_setting (F1217): a protected pack setting of one organization (site_id null) or of one site, from a site-local date. A
-- person drafts it (draft), a second administrator approves it (approved; never the drafter, ck_pack_site_setting_second_admin, the
-- FLT-56-AC4 409 approver_must_differ is the service answer and this CHECK the floor) or it is withdrawn (withdrawn, final). An approved
-- row is replaced by a newer approved row and becomes superseded (supersedes_id on the newer row names it). The lookup reads the approved
-- row in force on the site-local date: the site row, else the organization row, else the pack default (no row).
-- value is a JSON scalar (boolean, number or string: the seven fleet.dvir.* keys of R2 spec 2); its meaning per key is the pack data and
-- the service validates it. reason 3 to 500 characters (trimmed).
-- Freeze (tg_a_pack_site_setting_freeze, the rules.tg_rule_set_freeze shape of M006 / M075, WW001): a draft changes freely (value, reason,
-- effective_from, the approval or the withdrawal; a draft never moves to superseded); an approved row may only move to superseded with
-- value, reason, effective_from and the approval stamp unchanged; a superseded or withdrawn row never changes.
-- One approved row per (org, site or organization, pack, key, effective_from) (ux_pack_site_setting_approved, partial, nil uuid for the
-- organization row): two concurrent approvals of the same date, one wins, the other 23505 -> 409.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, SELECT, INSERT, UPDATE for ww_app (no DELETE
-- grant; tg_reject_delete WW002 and tg_reject_truncate for the owner too), tg_immutable_keys on the identity of the setting, an index on
-- every FK. Retention: record type pack_site_setting (system-seed.json), module config, keep (purge false), not regulated.
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.pack_site_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid,
  pack_code text CHECK (pack_code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  setting_key text CHECK (char_length(setting_key) BETWEEN 1 AND 120 AND setting_key ~ '^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*$') NOT NULL,
  value jsonb CHECK (jsonb_typeof(value) IN ('boolean','number','string')) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 3 AND 500) NOT NULL,
  effective_from date NOT NULL,
  status text DEFAULT 'draft' CHECK (status IN ('draft','approved','superseded','withdrawn')) NOT NULL,
  drafted_by uuid NOT NULL,
  drafted_at timestamptz DEFAULT now() NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  supersedes_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT pk_pack_site_setting PRIMARY KEY (org_id, id);
-- an approved or superseded row carries its approval (person and time); a draft or a withdrawn row never does
ALTER TABLE app.pack_site_setting ADD CONSTRAINT ck_pack_site_setting_approval CHECK (
  (approved_by IS NULL) = (approved_at IS NULL) AND (status IN ('approved','superseded')) = (approved_by IS NOT NULL));
-- D35 / RS-3 / FLT-56-AC4: a second administrator approves (never the drafter)
ALTER TABLE app.pack_site_setting ADD CONSTRAINT ck_pack_site_setting_second_admin CHECK (approved_by IS NULL OR approved_by <> drafted_by);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT ck_pack_site_setting_not_self CHECK (supersedes_id IS NULL OR supersedes_id <> id);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT fk_pack_site_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT fk_pack_site_setting_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT fk_pack_site_setting_drafted_by FOREIGN KEY (org_id, drafted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT fk_pack_site_setting_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.pack_site_setting ADD CONSTRAINT fk_pack_site_setting_supersedes_id FOREIGN KEY (org_id, supersedes_id) REFERENCES app.pack_site_setting (org_id, id);
CREATE UNIQUE INDEX ux_pack_site_setting_approved ON app.pack_site_setting (
  org_id, coalesce(site_id, '00000000-0000-0000-0000-000000000000'::uuid), pack_code, setting_key, effective_from) WHERE status = 'approved';
CREATE INDEX ix_pack_site_setting_key ON app.pack_site_setting (org_id, pack_code, setting_key, status, effective_from);
CREATE INDEX ix_pack_site_setting_site_id ON app.pack_site_setting (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_pack_site_setting_drafted_by ON app.pack_site_setting (org_id, drafted_by);
CREATE INDEX ix_pack_site_setting_approved_by ON app.pack_site_setting (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_pack_site_setting_supersedes_id ON app.pack_site_setting (org_id, supersedes_id) WHERE supersedes_id IS NOT NULL;
ALTER TABLE app.pack_site_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pack_site_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pack_site_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pack_site_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pack_site_setting TO ww_app; -- never deleted: no DELETE for the app role
-- a draft changes freely (never to superseded); an approved row only moves to superseded, its value, reason, date and approval frozen; a
-- superseded or withdrawn row never changes (the rules.tg_rule_set_freeze shape, WW001)
CREATE FUNCTION app.tg_pack_site_setting_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status IN ('superseded', 'withdrawn') THEN
    RAISE EXCEPTION '% pack setting % (%) is immutable; draft a new value', OLD.status, OLD.setting_key, OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_site_setting_frozen';
  END IF;
  IF OLD.status = 'draft' THEN
    IF NEW.status = 'superseded' THEN
      RAISE EXCEPTION 'draft pack setting % (%) cannot be superseded; approve or withdraw it', OLD.setting_key, OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_site_setting_frozen';
    END IF;
    RETURN NEW;
  END IF;
  -- OLD.status = 'approved'
  IF NOT (
    NEW.status IN ('approved', 'superseded')
    AND NEW.value = OLD.value AND NEW.reason = OLD.reason AND NEW.effective_from = OLD.effective_from
    AND NEW.approved_by IS NOT DISTINCT FROM OLD.approved_by
    AND NEW.approved_at IS NOT DISTINCT FROM OLD.approved_at) THEN
    RAISE EXCEPTION 'approved pack setting % (%) is immutable except approved -> superseded; draft a new value', OLD.setting_key, OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_site_setting_frozen';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pack_site_setting_freeze BEFORE UPDATE ON app.pack_site_setting FOR EACH ROW EXECUTE FUNCTION app.tg_pack_site_setting_freeze();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pack_site_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pack_site_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pack_site_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pack_site_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'site_id', 'pack_code', 'setting_key', 'drafted_by', 'drafted_at', 'supersedes_id', 'created_at', 'created_by');
