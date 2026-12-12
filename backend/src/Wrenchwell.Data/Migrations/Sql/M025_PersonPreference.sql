-- M025 (change run UX1, usability standard): what the PDM lacks for the shell's saved settings. Additive only.
-- 1. app.person_preference: one row per person and key (menu groups, narrow menu, favorites, recents, density, text size,
--    theme, saved filters per list). Visible only to the person it belongs to: the policy matches both app.org_id and
--    app.user_id (set transaction-locally by every tenant scope; '' for system jobs and operators, which see no rows).
--    Never deleted: removing a favorite or a saved filter is an update of the value.
-- 2. app.tenant_configuration.import_draft_days: how long an unfinished import draft is kept (1 to 365 days, default 30).
-- 3. app.import_batch: status 'discarded' (an unfinished import the person discarded) with discarded_at and discarded_by.
--    The status CHECK is widened; no existing value is removed or renamed.
CREATE TABLE app.person_preference (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  pref_key text CHECK (pref_key IN ('menu.groups','menu.narrow','menu.favorites','recents','view.density','view.text_size','view.theme') OR pref_key ~ '^filters\.[a-z0-9-]{1,40}$') NOT NULL,
  value jsonb CHECK (pg_column_size(value) <= 16384) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.person_preference ADD CONSTRAINT pk_person_preference PRIMARY KEY (org_id, id);
ALTER TABLE app.person_preference ADD CONSTRAINT uq_person_preference_key UNIQUE (org_id, user_id, pref_key);
ALTER TABLE app.person_preference ADD CONSTRAINT fk_person_preference_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.person_preference ADD CONSTRAINT fk_person_preference_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.person_preference ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.person_preference FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_person_isolation ON app.person_preference AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid AND user_id = NULLIF(current_setting('app.user_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid AND user_id = NULLIF(current_setting('app.user_id', true), '')::uuid);
REVOKE ALL ON app.person_preference FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.person_preference TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.person_preference FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.person_preference FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.person_preference FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.person_preference FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('user_id', 'pref_key');

ALTER TABLE app.tenant_configuration ADD COLUMN import_draft_days integer DEFAULT 30 NOT NULL;
ALTER TABLE app.tenant_configuration ADD CONSTRAINT ck_tenant_configuration_import_draft_days CHECK (import_draft_days BETWEEN 1 AND 365);

ALTER TABLE app.import_batch DROP CONSTRAINT import_batch_status_check;
ALTER TABLE app.import_batch ADD CONSTRAINT import_batch_status_check CHECK (status IN (
  'uploaded','validated','dry_run_done','committed','rejected','undone',
  'discarded'));
ALTER TABLE app.import_batch ADD COLUMN discarded_at timestamptz;
ALTER TABLE app.import_batch ADD COLUMN discarded_by uuid;
ALTER TABLE app.import_batch ADD CONSTRAINT ck_import_batch_discard_stamp CHECK ((status = 'discarded') = (discarded_at IS NOT NULL) AND (discarded_at IS NULL) = (discarded_by IS NULL));
ALTER TABLE app.import_batch ADD CONSTRAINT fk_import_batch_discarded_by FOREIGN KEY (org_id, discarded_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_import_batch_discarded_by ON app.import_batch (org_id, discarded_by) WHERE discarded_by IS NOT NULL;
