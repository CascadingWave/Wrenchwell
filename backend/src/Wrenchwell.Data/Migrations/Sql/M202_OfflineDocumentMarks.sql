-- M202 (Run 8 round R2, MR8-14, MOB-06; Run 8 Architecture Addendum section 3.3 as ruled R8-15; OfflineSync spec v1
-- section 5). Additive only. app.offline_document_mark marks an asset document (app.document, M009) OR a part
-- attachment (app.part_attachment, M061 - the SDS kind) for offline download. RETAINED: a mark is retired, never
-- deleted (tg_reject_delete, no DELETE grant); the live mark per target is unique while unretired. Audit events
-- mobile.document.marked/unmarked are written by the service in the same transaction (D34).
-- Locks: one new, empty table; no scan of existing data.
CREATE TABLE app.offline_document_mark (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  document_id uuid,
  part_attachment_id uuid,
  marked_by uuid NOT NULL,
  marked_at timestamptz DEFAULT now() NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.offline_document_mark ADD CONSTRAINT pk_offline_document_mark PRIMARY KEY (org_id, id);
-- exactly one target: an asset document or a part attachment, never both, never neither
ALTER TABLE app.offline_document_mark ADD CONSTRAINT ck_offline_document_mark_target CHECK (
  (document_id IS NOT NULL)::integer + (part_attachment_id IS NOT NULL)::integer = 1);
-- a retirement exactly with its stamps
ALTER TABLE app.offline_document_mark ADD CONSTRAINT ck_offline_document_mark_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.offline_document_mark ADD CONSTRAINT fk_offline_document_mark_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.offline_document_mark ADD CONSTRAINT fk_offline_document_mark_document FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.offline_document_mark ADD CONSTRAINT fk_offline_document_mark_part_attachment FOREIGN KEY (org_id, part_attachment_id) REFERENCES app.part_attachment (org_id, id);
ALTER TABLE app.offline_document_mark ADD CONSTRAINT fk_offline_document_mark_marked_by FOREIGN KEY (org_id, marked_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.offline_document_mark ADD CONSTRAINT fk_offline_document_mark_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one LIVE mark per target (re-marking after retirement makes a new row; history stays)
CREATE UNIQUE INDEX uq_offline_document_mark_live_document ON app.offline_document_mark (org_id, document_id) WHERE retired_at IS NULL AND document_id IS NOT NULL;
CREATE UNIQUE INDEX uq_offline_document_mark_live_attachment ON app.offline_document_mark (org_id, part_attachment_id) WHERE retired_at IS NULL AND part_attachment_id IS NOT NULL;
CREATE INDEX ix_offline_document_mark_marked_by ON app.offline_document_mark (org_id, marked_by);
CREATE INDEX ix_offline_document_mark_retired_by ON app.offline_document_mark (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.offline_document_mark ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.offline_document_mark FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.offline_document_mark AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.offline_document_mark FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.offline_document_mark TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.offline_document_mark FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.offline_document_mark FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.offline_document_mark FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.offline_document_mark FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'document_id', 'part_attachment_id', 'marked_by', 'marked_at', 'created_at', 'created_by');
