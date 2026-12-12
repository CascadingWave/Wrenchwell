-- M013 fix forward (decision D29, QA finding NC-6): audit.audit_event had a policy for ww_app only, so under FORCE RLS
-- an owner UPDATE/DELETE matched no rows and tg_reject_update_delete never fired (0 rows, no error). PDM NC-6 expects
-- the trigger exception WW001 for the owner (defense in depth). The owner gets a context-scoped policy: with app.org_id
-- set it sees that organization's rows like any worker, so its UPDATE/DELETE reach the trigger and raise WW001; it
-- can never insert (WITH CHECK false). No context still means no rows.
CREATE POLICY ww_owner_guard ON audit.audit_event AS PERMISSIVE FOR ALL TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (false);

DO $$
DECLARE p record;
BEGIN
  FOR p IN SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
           WHERE i.inhparent = 'audit.audit_event'::regclass LOOP
    EXECUTE format('CREATE POLICY ww_owner_guard ON audit.%I AS PERMISSIVE FOR ALL TO ww_owner '
      || 'USING (org_id = NULLIF(current_setting(%L, true), %L)::uuid) WITH CHECK (false)', p.relname, 'app.org_id', '');
  END LOOP;
END $$;

CREATE OR REPLACE FUNCTION audit.secure_partition(p text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
  EXECUTE format('ALTER TABLE audit.%I ENABLE ROW LEVEL SECURITY', p);
  EXECUTE format('ALTER TABLE audit.%I FORCE ROW LEVEL SECURITY', p);
  EXECUTE format('CREATE POLICY ww_tenant_isolation ON audit.%I AS PERMISSIVE FOR ALL TO ww_app '
    || 'USING (org_id = NULLIF(current_setting(%L, true), %L)::uuid) WITH CHECK (org_id = NULLIF(current_setting(%L, true), %L)::uuid)',
    p, 'app.org_id', '', 'app.org_id', '');
  EXECUTE format('CREATE POLICY ww_owner_guard ON audit.%I AS PERMISSIVE FOR ALL TO ww_owner '
    || 'USING (org_id = NULLIF(current_setting(%L, true), %L)::uuid) WITH CHECK (false)', p, 'app.org_id', '');
  EXECUTE format('REVOKE ALL ON audit.%I FROM PUBLIC, ww_app, ww_operator', p);
END $$;
