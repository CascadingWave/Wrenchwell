-- M282 (Run 15 R7 triage, QA Engineer, F1704; red first: Integration Audit/AuditPartitionMaintenanceTests): audit partition maintenance
-- no longer fails at a month boundary. audit.ensure_partitions (M005) creates the monthly partitions of audit.audit_event up to the
-- current UTC month + months_ahead. An audit row whose occurred_at lies in a month that has no partition yet is stored in
-- audit.audit_event_default (a maintenance lapse longer than the horizon, a server clock jump, or a pinned test clock). Creating that month
-- later raised 23514 "updated partition constraint for default partition audit_event_default would be violated by some row" and failed
-- the WHOLE call, so the partition step of every later upgrade (Wrenchwell.Tools migrate) failed from then on, and no later month was made.
-- Fix: each month is created inside its own block; a 23514 (check_violation) on the default partition rolls back that month only (the
-- block's subtransaction: no half-made partition, no policy, no grant change) and the month is reported with a WARNING and skipped; the
-- following months are still created. The audit rows are never moved, updated or deleted (append-only, tg_reject_update_delete and the
-- ww_owner_guard policy stay untouched); the skipped month's rows remain readable through audit.audit_event exactly as before.
-- Moving default rows into a new partition would need the append-only guards lifted inside the job; that is not done here and is a
-- follow-on for an Orchestrator ruling (F1704). Unchanged: the start month 2026-10, the partition names and bounds, secure_partition (M013),
-- the return value (the number of partitions created) and the grants (owner only; REVOKE from PUBLIC restated).
CREATE OR REPLACE FUNCTION audit.ensure_partitions(months_ahead int) RETURNS int LANGUAGE plpgsql AS $$
DECLARE
  m date := date '2026-10-01';
  stop date := (date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => months_ahead))::date;
  n int := 0;
  p text;
BEGIN
  WHILE m <= stop LOOP
    p := 'audit_event_' || to_char(m, 'YYYY_MM');
    IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = p) THEN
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
