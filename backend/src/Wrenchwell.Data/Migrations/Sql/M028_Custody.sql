-- M028 (Run 2 round E, AST-30 / INV-29 custody; decision D12; Functional Spec Custody v1 sections 4.1 to 4.3). Additive only.
-- The spec calls this migration M026; by the Gate 3 ruling F3 (numbering by build order: M026 passkey, M027 SAML,
-- M028 custody) it is M028.
-- Purpose: who has which portable asset (a tool is an asset in a portable class), since when, due back when, and in what
-- condition. One row per check-out; the row is closed by its check-in and is history from then on.
-- 1. app.asset_class.is_portable: only assets of a portable class can be checked out (the service guard; default false,
--    so every existing class stays non-portable until an administrator flags it).
-- 2. app.custody_record: tenant-owned, RLS ENABLE + FORCE with ww_tenant_isolation; every foreign key carries org_id, so
--    the asset, the site, the location and the users are always of the same organization.
--    RETENTION-GOVERNED (record type custody_record follows the asset, purge not supported): NO DELETE. ww_app holds
--    SELECT, INSERT and UPDATE only, and tg_reject_delete (WW002) stops a delete by any role, the owner included;
--    tg_reject_truncate stands. Mistakes are corrected by a new record or an audited check-in, never by deletion.
--    ux_custody_open_asset: at most one open ('out') record per asset; a second concurrent check-out is a 23505 that the
--    service maps to 409 custody_already_out.
--    tg_custody_returned_freeze (pattern tg_transfer_completed_freeze, M008): a returned record cannot change at all
--    (WW001); while out only the due date, the overdue bookkeeping and the transition to returned may change (WW003).
-- Condition codes (condition_out, condition_in) are codes of the organization's configuration list "Custody condition"
-- (owning area custody); they are stored as the code, as the spec defines, so a relabelled or deactivated value keeps
-- its meaning on existing records.
ALTER TABLE app.asset_class ADD COLUMN is_portable boolean DEFAULT false NOT NULL;

CREATE TABLE app.custody_record (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  asset_id uuid NOT NULL,
  holder_user_id uuid NOT NULL,
  checked_out_by uuid NOT NULL,
  site_id uuid NOT NULL,
  location_out_id uuid NOT NULL,
  checked_out_at timestamptz NOT NULL,
  due_back_at timestamptz NOT NULL,
  condition_out text CHECK (char_length(condition_out) BETWEEN 1 AND 60) NOT NULL,
  condition_out_note text CHECK (condition_out_note IS NULL OR char_length(condition_out_note) BETWEEN 1 AND 500),
  status text DEFAULT 'out' CHECK (status IN ('out','returned')) NOT NULL,
  overdue_flagged_at timestamptz,
  last_overdue_notice_on date,
  escalated_at timestamptz,
  checked_in_at timestamptz,
  checked_in_by uuid,
  condition_in text CHECK (condition_in IS NULL OR char_length(condition_in) BETWEEN 1 AND 60),
  condition_in_note text CHECK (condition_in_note IS NULL OR char_length(condition_in_note) BETWEEN 1 AND 500),
  return_reason text CHECK (return_reason IS NULL OR char_length(return_reason) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.custody_record ADD CONSTRAINT pk_custody_record PRIMARY KEY (org_id, id);
ALTER TABLE app.custody_record ADD CONSTRAINT ck_custody_record_due_after_out CHECK (due_back_at > checked_out_at);
ALTER TABLE app.custody_record ADD CONSTRAINT ck_custody_record_check_in_complete CHECK (
  (status = 'returned' AND checked_in_at IS NOT NULL AND checked_in_by IS NOT NULL AND condition_in IS NOT NULL)
  OR (status = 'out' AND checked_in_at IS NULL AND checked_in_by IS NULL AND condition_in IS NULL AND condition_in_note IS NULL AND return_reason IS NULL));
ALTER TABLE app.custody_record ADD CONSTRAINT ck_custody_record_in_after_out CHECK (checked_in_at IS NULL OR checked_in_at >= checked_out_at);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_holder_user_id FOREIGN KEY (org_id, holder_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_checked_out_by FOREIGN KEY (org_id, checked_out_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_checked_in_by FOREIGN KEY (org_id, checked_in_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.custody_record ADD CONSTRAINT fk_custody_record_location_out_id FOREIGN KEY (org_id, location_out_id) REFERENCES app.location_node (org_id, id);
CREATE UNIQUE INDEX ux_custody_open_asset ON app.custody_record (org_id, asset_id) WHERE status = 'out';
CREATE INDEX ix_custody_record_status_due ON app.custody_record (org_id, status, due_back_at);
CREATE INDEX ix_custody_record_holder ON app.custody_record (org_id, holder_user_id, status);
CREATE INDEX ix_custody_record_asset ON app.custody_record (org_id, asset_id, checked_out_at DESC);
CREATE INDEX ix_custody_record_site ON app.custody_record (org_id, site_id, status);
CREATE INDEX ix_custody_record_checked_out_by ON app.custody_record (org_id, checked_out_by);
CREATE INDEX ix_custody_record_checked_in_by ON app.custody_record (org_id, checked_in_by) WHERE checked_in_by IS NOT NULL;
CREATE INDEX ix_custody_record_location_out_id ON app.custody_record (org_id, location_out_id);
ALTER TABLE app.custody_record ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.custody_record FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.custody_record AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.custody_record FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.custody_record TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.custody_record FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.custody_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.custody_record FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.custody_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();

-- a returned custody record is frozen (history); while out only the due date, the overdue bookkeeping and the
-- transition to returned may change. Corrections are a new record or an audited check-in.
CREATE FUNCTION app.tg_custody_returned_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'returned' THEN
    RAISE EXCEPTION 'a returned custody record cannot change; record a new check-out' USING ERRCODE = 'WW001';
  END IF;
  IF NEW.asset_id IS DISTINCT FROM OLD.asset_id OR NEW.holder_user_id IS DISTINCT FROM OLD.holder_user_id
     OR NEW.checked_out_by IS DISTINCT FROM OLD.checked_out_by OR NEW.site_id IS DISTINCT FROM OLD.site_id
     OR NEW.location_out_id IS DISTINCT FROM OLD.location_out_id OR NEW.checked_out_at IS DISTINCT FROM OLD.checked_out_at
     OR NEW.condition_out IS DISTINCT FROM OLD.condition_out OR NEW.condition_out_note IS DISTINCT FROM OLD.condition_out_note
     OR NEW.client_time IS DISTINCT FROM OLD.client_time OR NEW.device_id IS DISTINCT FROM OLD.device_id
     OR NEW.created_at IS DISTINCT FROM OLD.created_at OR NEW.created_by IS DISTINCT FROM OLD.created_by THEN
    RAISE EXCEPTION 'only the due date, the overdue bookkeeping and the check-in may change on an open custody record' USING ERRCODE = 'WW003';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_custody_returned_freeze BEFORE UPDATE ON app.custody_record
  FOR EACH ROW EXECUTE FUNCTION app.tg_custody_returned_freeze();
