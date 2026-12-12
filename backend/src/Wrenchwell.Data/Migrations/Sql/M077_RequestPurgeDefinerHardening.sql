-- M077 (Run 7 round R2b, CO-R7-15: I-2, CSE-24 database part, I-1; Run 3 rulings 1 and 2; rulings register rows
-- CO-R7-15 / I-1 and CO-R7-15 / CSE-24). Additive only: M001-M076 are not edited. Data-free: no row is written, rewritten
-- or deleted. No table is created.
-- 1. I-2: the four older SECURITY DEFINER resolvers (M033 platform.resolve_intake_link, resolve_request_confirm_token,
--    resolve_request_status; M036 platform.resolve_request_resend) pinned search_path = pg_catalog, app with no pg_temp,
--    so an unqualified name could still be resolved from the caller's temporary schema ahead of nothing it pins last.
--    ALTER FUNCTION ... SET search_path = pg_catalog, app, pg_temp (no body change, no table lock), the form of every newer
--    definer (M059, M067, M072, M074). Every definer of this migration and M078 ends its search_path with pg_temp.
-- 2. CSE-24 (Run 3 ruling 2: keep the withdraw, keep the escalation until acknowledged): app.tg_request_snapshot_freeze is
--    replaced with CREATE OR REPLACE FUNCTION, the M033 body unchanged except one widening: a WITHDRAWN request that is
--    safety-flagged and not yet acknowledged (OLD.safety_flag AND OLD.safety_ack_at IS NULL) may also change exactly
--    safety_ack_at, safety_ack_by and safety_escalated_level (the acknowledgement T22 and the escalation T23 from withdrawn).
--    Every other column of a terminal request, and those three on any other terminal row (not withdrawn, not flagged, or
--    already acknowledged), stays frozen: WW001. safety_flag itself is not in the list (a withdrawn row cannot be unflagged).
--    Same name, signature, LANGUAGE plpgsql, SECURITY INVOKER and no search_path setting (the M074/M076 trigger-function
--    replacement idiom); the trigger tg_request_snapshot_freeze is not recreated.
-- 3. I-1 (Run 3 ruling 1: revoke the grants and purge through a SECURITY DEFINER function):
--    a. REVOKE DELETE FROM ww_app on the six M035 request-family tables: app.work_request, request_contact,
--       request_attachment, request_status_history, comment and contact_mail_outbox. Their rules.tg_guard_retention_delete
--       and app.tg_request_purge_terminal triggers stay and still fire on every delete. The comment children of M040
--       (comment_revision, comment_mention, comment_attachment) were never granted DELETE; they go only by the ON DELETE
--       CASCADE of their comment (app.tg_comment_child_delete, unchanged).
--    b. Owner policies, because FORCE RLS applies to the owner and ww_tenant_isolation names ww_app only (the M059
--       ww_owner_balance pattern):
--       - ww_owner_purge FOR DELETE TO ww_owner on the six tables: the CURRENT organization (app.org_id) AND the row
--         belongs to a request the purge function nominated for this call (app.purge_request_ids, set locally by
--         rules.purge_request_family and cleared before it returns; a comment also needs subject_type = 'request'). Spike
--         finding (Gate 3 F15): in PostgreSQL a DELETE whose WHERE clause reads the table's columns also applies the
--         table's SELECT policies, so a FOR DELETE policy alone deletes nothing from "DELETE ... WHERE id = ANY(...)" (zero
--         rows, no error). Rather than give ww_owner a SELECT policy on the six tables (a read the ruling does not need),
--         the function runs unqualified DELETE statements and the row choice lives in this DELETE policy, which is
--         narrower than an org-wide grant: the owner may delete only the nominated request family of the current
--         organization, and only while the function runs.
--       - ww_owner_purge_read FOR SELECT TO ww_owner on rules.purge_record, rules.purge_policy, rules.retention_stamp and
--         rules.legal_hold, current organization only: rules.tg_guard_retention_delete (SECURITY INVOKER) runs as the
--         function owner inside the purge and reads exactly those four. rules.record_type has no row-level security and is
--         owned by ww_owner (no grant needed).
--    c. rules.purge_request_family(p_record_ids uuid[]) RETURNS integer: SECURITY DEFINER (owner ww_owner, the migration
--       role), search_path pg_catalog, app, rules, pg_temp; EXECUTE revoked from PUBLIC and granted to ww_app only. No
--       organization in context: WW002 (fail closed). It nominates the ids, deletes the children (comment, cascading to its
--       M040 children; contact_mail_outbox; request_attachment; request_status_history; request_contact), then the
--       work_request rows, and returns the number of work_request rows deleted. Ids of another organization, unknown ids
--       and ids of other record types match no row (0). The delete guard decides everything else exactly as before: the
--       caller's app.purge_record_id must name a purge record of an approved work_request purge policy, each request's
--       stamp must be eligible_kept and expired, no legal hold may cover it (WW002), and only a terminal request goes
--       (tg_request_purge_terminal, WW002). The file objects of request attachments are not touched (purged as their own
--       record type, as before).
--    RetentionService.ExecuteAsync calls this function for record type work_request (the C# side, CO-R7-15 builder); every
--    other record type keeps the generic DELETE path and its own grant (listed in the CSE-26c DELETE-grant allow-list).
-- Locks: ALTER FUNCTION and CREATE OR REPLACE FUNCTION take no table lock; REVOKE and CREATE POLICY take a brief
-- ACCESS EXCLUSIVE lock on each table (catalog only, no rewrite).

-- ---------------------------------------------------------------- 1. I-2: definer search_path ends with pg_temp
ALTER FUNCTION platform.resolve_intake_link(bytea) SET search_path = pg_catalog, app, pg_temp;
ALTER FUNCTION platform.resolve_request_confirm_token(bytea) SET search_path = pg_catalog, app, pg_temp;
ALTER FUNCTION platform.resolve_request_status(text, bytea) SET search_path = pg_catalog, app, pg_temp;
ALTER FUNCTION platform.resolve_request_resend(text, text) SET search_path = pg_catalog, app, pg_temp;

-- ---------------------------------------------------------------- 2. CSE-24: a withdrawn, unacknowledged safety request stays acknowledgeable
CREATE OR REPLACE FUNCTION app.tg_request_snapshot_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  snapshot text[] := ARRAY['submitted_description','submitted_at','reference_code','source','contact_id','intake_link_id'];
  link_cols text[] := ARRAY['duplicate_of_request_id','duplicate_of_work_order_id','row_version','updated_at','updated_by'];
  safety_cols text[] := ARRAY['safety_ack_at','safety_ack_by','safety_escalated_level'];
  movable text[];
  c text;
BEGIN
  FOREACH c IN ARRAY snapshot LOOP
    IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % of a request is the submitted snapshot and never changes', c USING ERRCODE = 'WW001';
    END IF;
  END LOOP;
  IF OLD.status IN ('converted','declined','duplicate','withdrawn','spam') THEN
    IF NEW.status = OLD.status THEN
      movable := link_cols;
      IF OLD.status = 'withdrawn' AND OLD.safety_flag AND OLD.safety_ack_at IS NULL THEN
        movable := link_cols || safety_cols; -- CSE-24: acknowledge (T22) and escalate (T23) a withdrawn safety concern
      END IF;
      IF (to_jsonb(NEW) - movable) IS DISTINCT FROM (to_jsonb(OLD) - movable) THEN
        RAISE EXCEPTION 'request % is %; only its link columns may change', OLD.reference_code, OLD.status USING ERRCODE = 'WW001';
      END IF;
    ELSIF NOT ((OLD.status = 'duplicate' AND NEW.status = 'new') OR (OLD.status = 'spam' AND NEW.status = 'new')
               OR (OLD.status = 'declined' AND NEW.status = 'in_review')) THEN
      RAISE EXCEPTION 'request % is % and cannot move to %', OLD.reference_code, OLD.status, NEW.status USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3a. I-1: no direct DELETE by the application role
REVOKE DELETE ON app.work_request FROM ww_app;
REVOKE DELETE ON app.request_contact FROM ww_app;
REVOKE DELETE ON app.request_attachment FROM ww_app;
REVOKE DELETE ON app.request_status_history FROM ww_app;
REVOKE DELETE ON app.comment FROM ww_app;
REVOKE DELETE ON app.contact_mail_outbox FROM ww_app;

-- ---------------------------------------------------------------- 3b. owner policies (current organization, nominated family only)
CREATE POLICY ww_owner_purge ON app.work_request AS PERMISSIVE FOR DELETE TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
         AND id = ANY (coalesce(string_to_array(NULLIF(current_setting('app.purge_request_ids', true), ''), ',')::uuid[], '{}'::uuid[])));
CREATE POLICY ww_owner_purge ON app.request_contact AS PERMISSIVE FOR DELETE TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
         AND request_id = ANY (coalesce(string_to_array(NULLIF(current_setting('app.purge_request_ids', true), ''), ',')::uuid[], '{}'::uuid[])));
CREATE POLICY ww_owner_purge ON app.request_attachment AS PERMISSIVE FOR DELETE TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
         AND request_id = ANY (coalesce(string_to_array(NULLIF(current_setting('app.purge_request_ids', true), ''), ',')::uuid[], '{}'::uuid[])));
CREATE POLICY ww_owner_purge ON app.request_status_history AS PERMISSIVE FOR DELETE TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
         AND request_id = ANY (coalesce(string_to_array(NULLIF(current_setting('app.purge_request_ids', true), ''), ',')::uuid[], '{}'::uuid[])));
CREATE POLICY ww_owner_purge ON app.comment AS PERMISSIVE FOR DELETE TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid AND subject_type = 'request'
         AND subject_id = ANY (coalesce(string_to_array(NULLIF(current_setting('app.purge_request_ids', true), ''), ',')::uuid[], '{}'::uuid[])));
CREATE POLICY ww_owner_purge ON app.contact_mail_outbox AS PERMISSIVE FOR DELETE TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
         AND request_id = ANY (coalesce(string_to_array(NULLIF(current_setting('app.purge_request_ids', true), ''), ',')::uuid[], '{}'::uuid[])));

-- the delete guard (SECURITY INVOKER) reads these four as the function owner during the purge
CREATE POLICY ww_owner_purge_read ON rules.purge_record AS PERMISSIVE FOR SELECT TO ww_owner USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
CREATE POLICY ww_owner_purge_read ON rules.purge_policy AS PERMISSIVE FOR SELECT TO ww_owner USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
CREATE POLICY ww_owner_purge_read ON rules.retention_stamp AS PERMISSIVE FOR SELECT TO ww_owner USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
CREATE POLICY ww_owner_purge_read ON rules.legal_hold AS PERMISSIVE FOR SELECT TO ww_owner USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);

-- ---------------------------------------------------------------- 3c. the purge function
CREATE FUNCTION rules.purge_request_family(p_record_ids uuid[]) RETURNS integer
  LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, app, rules, pg_temp AS $$
DECLARE purged integer;
BEGIN
  IF NULLIF(current_setting('app.org_id', true), '') IS NULL THEN
    RAISE EXCEPTION 'purge_request_family: no organization in context' USING ERRCODE = 'WW002';
  END IF;
  IF p_record_ids IS NULL OR cardinality(p_record_ids) = 0 THEN
    RETURN 0;
  END IF;
  -- nominate the family for ww_owner_purge (transaction-local; cleared below). The statements below are deliberately
  -- unqualified: the DELETE policy chooses the rows (current organization AND nominated request), see the header, 3b.
  PERFORM set_config('app.purge_request_ids', array_to_string(p_record_ids, ','), true);
  DELETE FROM app.comment;                 -- cascades to comment_revision, comment_mention, comment_attachment
  DELETE FROM app.contact_mail_outbox;
  DELETE FROM app.request_attachment;
  DELETE FROM app.request_status_history;
  DELETE FROM app.request_contact;         -- fk_work_request_contact_id is DEFERRABLE INITIALLY DEFERRED
  DELETE FROM app.work_request;
  GET DIAGNOSTICS purged = ROW_COUNT;
  PERFORM set_config('app.purge_request_ids', '', true);
  RETURN purged;
END $$;
REVOKE ALL ON FUNCTION rules.purge_request_family(uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION rules.purge_request_family(uuid[]) TO ww_app;
