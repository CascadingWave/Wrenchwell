-- M295 (Run 18 Gate 4 review fix O3; register F2024, RS identity). Additive only: M001-M294 are not edited; one new, empty table.
-- app.sync_quarantine_rate: one small counter row per mobile device for the quarantine intake's per-minute limit. Every received
-- envelope counts (a replay of a held envelope and an empty batch too, as the pre-Run-18 in-process counter did), and the count is the
-- same for every API copy behind a load balancer. The intake takes a transaction-scoped advisory lock per device, then moves the window
-- (a new minute starts the count again) and adds the batch's envelopes in one UPDATE; over the limit the request is refused (429) and
-- its transaction, the increment included, rolls back.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id; one
-- row per device (unique (org_id, device_id)). ww_app holds SELECT, INSERT, UPDATE (no DELETE, no TRUNCATE); never deleted; row_version
-- bumped by tg_bump_row_version; device_id, created_at and created_by immutable. Operational scratch: no personal data (a device id, a
-- minute and a count); not retention-governed. No SECURITY DEFINER function is added.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization and app.mobile_device for an instant.

CREATE TABLE app.sync_quarantine_rate (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  device_id uuid NOT NULL,
  window_start timestamptz DEFAULT now() NOT NULL,
  envelope_count integer DEFAULT 0 NOT NULL CHECK (envelope_count >= 0),
  row_version integer DEFAULT 1 NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL
);
ALTER TABLE app.sync_quarantine_rate ADD CONSTRAINT pk_sync_quarantine_rate PRIMARY KEY (org_id, id);
ALTER TABLE app.sync_quarantine_rate ADD CONSTRAINT uq_sync_quarantine_rate_device UNIQUE (org_id, device_id);
ALTER TABLE app.sync_quarantine_rate ADD CONSTRAINT fk_sync_quarantine_rate_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.sync_quarantine_rate ADD CONSTRAINT fk_sync_quarantine_rate_device FOREIGN KEY (org_id, device_id) REFERENCES app.mobile_device (org_id, id);
ALTER TABLE app.sync_quarantine_rate ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.sync_quarantine_rate FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.sync_quarantine_rate AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.sync_quarantine_rate FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.sync_quarantine_rate TO ww_app; -- no DELETE, no TRUNCATE

CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.sync_quarantine_rate FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.sync_quarantine_rate FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.sync_quarantine_rate FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.sync_quarantine_rate FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('device_id', 'created_at', 'created_by');
