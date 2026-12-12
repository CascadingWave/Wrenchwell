-- M005 hand-written controls: monthly partitions of audit.audit_event (PDM section 6).
-- A DEFAULT partition catches any insert outside existing ranges. Every partition gets FORCE RLS and the tenant
-- policy; ww_app and ww_operator have no privilege on partitions (access only through the parent).
-- audit.ensure_partitions is run by the migrate tooling as ww_owner (Wrenchwell.Tools partitions --ahead 3).
CREATE FUNCTION audit.secure_partition(p text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
  EXECUTE format('ALTER TABLE audit.%I ENABLE ROW LEVEL SECURITY', p);
  EXECUTE format('ALTER TABLE audit.%I FORCE ROW LEVEL SECURITY', p);
  EXECUTE format('CREATE POLICY ww_tenant_isolation ON audit.%I AS PERMISSIVE FOR ALL TO ww_app '
    || 'USING (org_id = NULLIF(current_setting(%L, true), %L)::uuid) WITH CHECK (org_id = NULLIF(current_setting(%L, true), %L)::uuid)',
    p, 'app.org_id', '', 'app.org_id', '');
  EXECUTE format('REVOKE ALL ON audit.%I FROM PUBLIC, ww_app, ww_operator', p);
END $$;

CREATE FUNCTION audit.ensure_partitions(months_ahead int) RETURNS int LANGUAGE plpgsql AS $$
DECLARE
  m date := date '2026-10-01';
  stop date := (date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => months_ahead))::date;
  n int := 0;
  p text;
BEGIN
  WHILE m <= stop LOOP
    p := 'audit_event_' || to_char(m, 'YYYY_MM');
    IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = p) THEN
      EXECUTE format('CREATE TABLE audit.%I PARTITION OF audit.audit_event FOR VALUES FROM (%L) TO (%L)',
        p, to_char(m, 'YYYY-MM-DD') || ' 00:00:00+00', to_char((m + interval '1 month')::date, 'YYYY-MM-DD') || ' 00:00:00+00');
      PERFORM audit.secure_partition(p);
      n := n + 1;
    END IF;
    m := (m + interval '1 month')::date;
  END LOOP;
  RETURN n;
END $$;
REVOKE ALL ON FUNCTION audit.ensure_partitions(int), audit.secure_partition(text) FROM PUBLIC;

CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT;
SELECT audit.secure_partition('audit_event_default');
SELECT audit.ensure_partitions(3);
