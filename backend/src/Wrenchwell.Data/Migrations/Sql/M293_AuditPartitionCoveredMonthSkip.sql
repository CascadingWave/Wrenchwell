-- M293 (Run 17 R2, FX17-20, the F1704 follow-on; rulings F1906, F1912; RS tamper resistance): audit.ensure_partitions also skips a month whose
-- first instant is already covered by an existing partition of audit.audit_event. The operator command AuditDefaultRepartition (Wrenchwell.Tools
-- audit-repartition-default) attaches the former default partition for the contiguous months its rows hold, named after the first month; the
-- later months of that range have no partition of their own name, and creating one would fail with an overlap error (42P17), which the M282
-- block does not catch, so every later upgrade would fail. Relaxing only: the start month 2026-10, the names, bounds, secure_partition, the
-- check_violation skip of M282, the return value and the grants (owner only) are unchanged. M005 and M282 are not edited. No SECURITY DEFINER.
CREATE OR REPLACE FUNCTION audit.ensure_partitions(months_ahead int) RETURNS int LANGUAGE plpgsql AS $$
DECLARE
  m date := date '2026-10-01';
  stop date := (date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => months_ahead))::date;
  n int := 0;
  p text;
BEGIN
  WHILE m <= stop LOOP
    p := 'audit_event_' || to_char(m, 'YYYY_MM');
    IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = p)
       AND NOT EXISTS (
         SELECT 1 FROM (
           SELECT regexp_match(pg_get_expr(c.relpartbound, c.oid), 'FROM \(''([^'']+)''\) TO \(''([^'']+)''\)') AS b
           FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
           WHERE i.inhparent = 'audit.audit_event'::regclass) x
         WHERE x.b IS NOT NULL AND (x.b[1])::timestamptz <= (m::timestamp AT TIME ZONE 'UTC') AND (x.b[2])::timestamptz > (m::timestamp AT TIME ZONE 'UTC')) THEN
      BEGIN
        EXECUTE format('CREATE TABLE audit.%I PARTITION OF audit.audit_event FOR VALUES FROM (%L) TO (%L)',
          p, to_char(m, 'YYYY-MM-DD') || ' 00:00:00+00', to_char((m + interval '1 month')::date, 'YYYY-MM-DD') || ' 00:00:00+00');
        PERFORM audit.secure_partition(p);
        n := n + 1;
      EXCEPTION WHEN check_violation THEN
        RAISE WARNING 'audit partition % skipped: audit_event_default holds rows of that month (they stay there, append-only)', p;
      END;
    END IF;
    m := (m + interval '1 month')::date;
  END LOOP;
  RETURN n;
END $$;
REVOKE ALL ON FUNCTION audit.ensure_partitions(int) FROM PUBLIC;
