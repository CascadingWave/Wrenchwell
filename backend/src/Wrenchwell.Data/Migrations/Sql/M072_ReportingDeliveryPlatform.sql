-- M072 (Run 6 round R4, delivery, API, webhooks, sandbox, onboarding and BI views: RPT-03, RPT-21, RPT-24, PLT-30, PLT-32,
-- PLT-54; Run 6 Architecture Addendum D12, D17, D19, D20, D21, D22, D26, D27 as revised by A1, A8, A9, A10; R4 build contract
-- sections 0 and 1). Additive only: M001-M071 are not edited. Nothing is deleted and no existing value is rewritten. Every NEW
-- tenant table follows D22 exactly as M069-M071: composite primary key (org_id, id), UUIDv7 id, every foreign key carries
-- org_id, RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, tg_reject_truncate, tg_immutable_keys (WW003)
-- and tg_bump_row_version on the mutable tables, an index on every foreign key. No new table has a DELETE grant
-- (tg_reject_delete, WW002; ruling K323). The three logs report_delivery, webhook_event and webhook_delivery_log are
-- append-only (SELECT and INSERT only); their retention periods (400, 90 and 400 days, D21 / RS9) are recorded as record
-- types and the purge itself is left to a later owner-run purge path (listed for Scott): nothing deletes in Run 6. Guard
-- errors are WW001 with the constraint label.
-- 1. app.report_schedule (RPT-03, RPT-21, D12; retained, retire only): kind report_delivery | executive_summary; the source is
--    exactly one saved report OR one dashboard (ck_report_schedule_one_source, 422 schedule_source_invalid); an executive
--    summary is a monthly dashboard schedule (ck_report_schedule_executive); a dashboard or executive summary delivers the
--    print link only (ck_report_schedule_format, 422 schedule_format_invalid). frequency daily | weekly (day_of_week 1-7, ISO) |
--    monthly (day_of_month 1-28 OR last_day) (ck_report_schedule_cadence, 422 schedule_time_invalid); time_of_day in the
--    organization zone, whole minutes. state active | paused (with a reason) | retired (when, who, why). name 2-80 unique among
--    non-retired schedules ignoring case and outer spaces (ux_report_schedule_name, 409 schedule_name_taken). next_run_local
--    (organization-zone wall time of the next due slot) drives the job (ix_report_schedule_due). A retirement is final
--    (tg_report_schedule_guard, WW001 ck_report_schedule_retired_final). kind, owner_user_id, created_at, created_by immutable.
-- 2. app.report_schedule_recipient (RS3; retained): USERS only (no address column). Removed once with removed_reason
--    recipient_inactive | access_lost (the job; removed_by null) | removed_by_owner (removed_by named); a line is never edited
--    otherwise (tg_report_schedule_recipient_guard, WW001 ck_report_schedule_recipient_final). One live line per schedule and
--    user (ux_report_schedule_recipient_live). The cap (reporting.schedule.max_recipients) is rule data, checked by the service.
-- 3. app.report_schedule_run (D26; retained): the claim row of one schedule and period. uq_report_schedule_run_period UNIQUE
--    (org_id, schedule_id, period_key) is the claim: the job writes INSERT ... ON CONFLICT ON CONSTRAINT
--    uq_report_schedule_run_period DO NOTHING before it builds anything, so a retried or parallel run delivers nothing twice.
--    status claimed > completed | failed; a stale claim may be re-claimed (claimed_at refreshed); a failed run is retried once
--    (failed > claimed with attempt + 1, attempt at most 2); a completed run never changes (tg_report_schedule_run_guard, WW001
--    ck_report_schedule_run_final / ck_report_schedule_run_transition). error_type is a type code only (never content).
--    Retained (the claim must outlive its deliveries: report_delivery.run_id references it).
-- 4. app.report_delivery (D12, D21; APPEND-ONLY, retention 400 days recorded, no DELETE): one recipient outcome. status delivered |
--    skipped_inactive | skipped_no_access | failed with a reason code exactly when not delivered (ck_report_delivery_reason);
--    method in_app | email_enqueued | csv_file (required when delivered); row_count and content_hash (SHA-256 hex) of a
--    delivered row, NEVER the rows; a skipped row holds no content at all (ck_report_delivery_skipped_empty). schedule_id and
--    run_id are null for a "Send now" (RPT-21 recorded send); a run row is unique per run, recipient and method
--    (ux_report_delivery_once). ww_app: SELECT, INSERT; tg_reject_update, tg_reject_delete.
-- 5. app.webhook_subscription (PLT-30, D17, C-09; retained, revoke only): service account, event types (non-empty subset of the
--    six A9 types), optional site narrowing, optional target URL stored for the consumer's own tooling (the service validates the secure scheme; NEVER called: no
--    outbound HTTP, RS6). The secret is stored ONLY as Data Protection ciphertext (secret_protected; entry PLT-30: "stored
--    encrypted with Data Protection (never hashed: HMAC needs it)"), with secret_last4 and secret_version; revoke destroys it
--    (ck_webhook_subscription_secret: null exactly when revoked). A rotation bumps secret_version by one
--    (tg_webhook_subscription_guard, WW001 ck_webhook_subscription_rotation); a revocation is final (WW001
--    ck_webhook_subscription_revoked_final). name 1-120 unique among non-revoked (ux_webhook_subscription_name, 409
--    webhook_name_taken). service_account_id, created_at, created_by immutable.
-- 6. app.webhook_event (A9; APPEND-ONLY signed outbox, retention 90 days recorded, no DELETE): one thin event for one subscription.
--    seq is monotonic per subscription (allocated from webhook_cursor.last_seq; uq_webhook_event_seq); one event per
--    subscription, type and source reference (uq_webhook_event_source: a parallel or repeated fan-out inserts nothing, 23505).
--    payload (a JSON object, at most 4 096 bytes: ids, type, site, subject, time; never cost, names or free text, the service
--    builds it), payload_sha256 and the stored signature "t=<unix>,v1=<hex HMAC-SHA256>" with the secret_version that signed it.
-- 7. app.webhook_delivery_log (APPEND-ONLY, retention 400 days recorded, no DELETE): one pull, acknowledgement or per-event outcome
--    (served | acknowledged | withheld_scope | withheld_site | suppressed_paused | suppressed_sandbox |
--    suppressed_push_unavailable | dead | requeued). It names events by seq (not by key: an event's retention is 90 days, its log
--    row's 400), never the payload, an IP address or a URL. A requeue names who and why (ck_webhook_delivery_log_requeued).
-- 8. app.webhook_cursor (retained): one row per subscription (uq_webhook_cursor_subscription): last_seq (the seq allocator),
--    last_served_seq, last_acked_seq, audit_seq_emitted (the fan-out position in the organization audit chain) and
--    last_poll_at. Forward only (tg_webhook_cursor_guard, WW001 ck_webhook_cursor_forward).
-- 9. app.onboarding_progress (PLT-54, A10, C-11; retained): ONE row per organization (uq_onboarding_progress_org). state
--    draft | done (completed exactly with when and who); chosen_kinds (subset of the five import kinds); skips (a JSON object of
--    per-kind skip choices, at most 4 096 bytes); current_step 1-7; started_by (the owner of the draft). A done row changes only
--    by an administrator reset to draft with a reason (tg_onboarding_progress_guard, WW001 ck_onboarding_progress_done_final).
-- 10. platform.organization (PLT-32, D19, A8): org_kind production | sandbox (default production; immutable after insert,
--    tg_organization_kind_guard WW003), sandbox_parent_org_id (the production tenant a sandbox is for; a production
--    organization only, WW001 ck_organization_sandbox_parent), sandbox_seed_state seeding | ready | resetting | reset_failed and
--    sandbox_last_reset_at, all null on a production organization (ck_organization_sandbox_fields). Grants: ww_operator inserts
--    the four columns and updates the seed state and reset time; ww_app reads org_kind and sandbox_seed_state.
-- 11. platform.tenant_lifecycle_event.event_kind gains sandbox_created and sandbox_reset; app.outbox_message.status gains
--    suppressed (A8: a sandbox email row is written suppressed and never claimed; ix_outbox_message_due already excludes it).
--    Both CHECKs are dropped and re-added under their own names with every earlier value kept (the M020 / M043 / M066 / M071
--    pattern), NOT VALID and then validated.
-- 12. BI read-only access (RPT-24, D27 revised by A1, RS8; installed mode only): the NOLOGIN role ww_reporting (created by the
--    bootstrap step, or here when the migrating role may create roles; never a superuser, never BYPASSRLS);
--    reporting.bi_login (the installation-level registry of BI login roles: role oid, name and organization; kept in the
--    reporting schema, outside the tenant schemas, so the complete tenant export and the catalog guards never treat it as
--    tenant data; FORCE RLS with the owner-only policy ww_owner_registry; no grant to any application role);
--    reporting.register_bi_login(role, org_id) and reporting.unregister_bi_login(role) (EXECUTE revoked from PUBLIC: the owner
--    or a superuser only); reporting.bi_org_for_role(name) (SECURITY DEFINER, search_path pinned: the registered organization
--    of an active, installed-mode organization, answered only for the session's own role or a role it is a member of) and
--    reporting.current_bi_org() (passes current_user to it; NULL when unregistered, so a BI login fails closed). The five views
--    reporting.bi_work_orders, bi_pm_cycles, bi_assets, bi_downtime and bi_kpi_snapshots (security_invoker, organization-wide:
--    site scope is NOT enforced, PARTIAL by ruling RS8) are granted to ww_reporting only. Every base table they read gets a
--    PERMISSIVE FOR SELECT TO ww_reporting policy ww_bi_read keyed to (SELECT reporting.current_bi_org()) and a COLUMN-level
--    grant of exactly the columns the views need: no cost, price, rate or value column (except the value of a KPI that needs
--    no cost: the kpi_snapshot policy also requires reporting.bi_kpi_cost_free, a SECURITY DEFINER read of needs_cost through
--    the BI-session-only owner policy ww_owner_bi_lookup), no personal column (user ids, names, emails), no free text
--    (titles, descriptions, notes, reasons) and no audit column (created and updated, at and by; nothing in audit.*). The
--    application session variable app.org_id plays no part in these policies, so a SET app.org_id never widens a BI login.
-- Not here, by design: record types, retention defaults and notification types (system-seed.json); the isolation classes
-- (tests). Locks: eight new, empty tables; ADD COLUMN with a constant default on platform.organization is catalog-only; the
-- CHECK re-adds take a brief ACCESS EXCLUSIVE lock on platform.organization, platform.tenant_lifecycle_event and
-- app.outbox_message and each VALIDATE scans its table once (SHARE UPDATE EXCLUSIVE); CREATE POLICY and the column grants are
-- catalog-only.

-- ---------------------------------------------------------------- 1. report_schedule (RPT-03, RPT-21)
CREATE TABLE app.report_schedule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 2 AND 80) NOT NULL,
  kind text DEFAULT 'report_delivery' CHECK (kind IN ('report_delivery','executive_summary')) NOT NULL,
  saved_report_id uuid,
  dashboard_id uuid,
  frequency text CHECK (frequency IN ('daily','weekly','monthly')) NOT NULL,
  day_of_week smallint CHECK (day_of_week IS NULL OR day_of_week BETWEEN 1 AND 7),
  day_of_month smallint CHECK (day_of_month IS NULL OR day_of_month BETWEEN 1 AND 28),
  last_day boolean DEFAULT false NOT NULL,
  time_of_day time CHECK (extract(second FROM time_of_day) = 0) NOT NULL,
  format text CHECK (format IN ('csv','print_link')) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','paused','retired')) NOT NULL,
  paused_reason text CHECK (paused_reason IS NULL OR char_length(btrim(paused_reason)) BETWEEN 3 AND 300),
  owner_user_id uuid NOT NULL,
  next_run_local timestamp,
  last_run_at timestamptz,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.report_schedule ADD CONSTRAINT pk_report_schedule PRIMARY KEY (org_id, id);
-- the content is exactly one saved report or one dashboard (422 schedule_source_invalid)
ALTER TABLE app.report_schedule ADD CONSTRAINT ck_report_schedule_one_source CHECK (num_nonnulls(saved_report_id, dashboard_id) = 1);
-- daily: no day; weekly: the ISO day of week; monthly: a day 1-28 or the last day, exactly one (422 schedule_time_invalid)
ALTER TABLE app.report_schedule ADD CONSTRAINT ck_report_schedule_cadence CHECK (
  (frequency = 'daily' AND day_of_week IS NULL AND day_of_month IS NULL AND NOT last_day)
  OR (frequency = 'weekly' AND day_of_week IS NOT NULL AND day_of_month IS NULL AND NOT last_day)
  OR (frequency = 'monthly' AND day_of_week IS NULL AND ((day_of_month IS NOT NULL) <> last_day)));
-- a CSV file comes from a saved report only; a dashboard and the executive summary deliver the print link (422 schedule_format_invalid)
ALTER TABLE app.report_schedule ADD CONSTRAINT ck_report_schedule_format CHECK (
  format = 'print_link' OR (kind = 'report_delivery' AND saved_report_id IS NOT NULL));
-- the executive summary (RPT-21) is a monthly schedule of a dashboard (the operations-leader page)
ALTER TABLE app.report_schedule ADD CONSTRAINT ck_report_schedule_executive CHECK (
  kind <> 'executive_summary' OR (dashboard_id IS NOT NULL AND frequency = 'monthly'));
-- paused exactly with a reason
ALTER TABLE app.report_schedule ADD CONSTRAINT ck_report_schedule_paused CHECK ((state = 'paused') = (paused_reason IS NOT NULL));
-- retired exactly with when, who and why
ALTER TABLE app.report_schedule ADD CONSTRAINT ck_report_schedule_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL)
  AND (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retired_reason IS NULL));
ALTER TABLE app.report_schedule ADD CONSTRAINT fk_report_schedule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_schedule ADD CONSTRAINT fk_report_schedule_saved_report_id FOREIGN KEY (org_id, saved_report_id) REFERENCES app.saved_report (org_id, id);
ALTER TABLE app.report_schedule ADD CONSTRAINT fk_report_schedule_dashboard_id FOREIGN KEY (org_id, dashboard_id) REFERENCES app.dashboard (org_id, id);
ALTER TABLE app.report_schedule ADD CONSTRAINT fk_report_schedule_owner_user_id FOREIGN KEY (org_id, owner_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_schedule ADD CONSTRAINT fk_report_schedule_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the name is unique among non-retired schedules, ignoring case and outer spaces (409 schedule_name_taken)
CREATE UNIQUE INDEX ux_report_schedule_name ON app.report_schedule (org_id, lower(btrim(name))) WHERE state <> 'retired';
-- the job's read: the active schedules that are due
CREATE INDEX ix_report_schedule_due ON app.report_schedule (org_id, state, next_run_local) WHERE state = 'active';
CREATE INDEX ix_report_schedule_saved_report_id ON app.report_schedule (org_id, saved_report_id) WHERE saved_report_id IS NOT NULL;
CREATE INDEX ix_report_schedule_dashboard_id ON app.report_schedule (org_id, dashboard_id) WHERE dashboard_id IS NOT NULL;
-- "My schedules" (also the owner_user_id key's index)
CREATE INDEX ix_report_schedule_owner ON app.report_schedule (org_id, owner_user_id, state);
CREATE INDEX ix_report_schedule_retired_by ON app.report_schedule (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.report_schedule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_schedule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_schedule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_schedule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.report_schedule TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.report_schedule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_schedule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_schedule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_schedule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kind', 'owner_user_id', 'created_at', 'created_by');

-- a retirement is final: a retired schedule never changes again and never runs (WW001, labelled). Fires after tg_immutable_keys.
CREATE FUNCTION app.tg_report_schedule_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'retired' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Report schedule % is retired; a retirement is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_schedule_retired_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_report_schedule_guard BEFORE UPDATE ON app.report_schedule
  FOR EACH ROW EXECUTE FUNCTION app.tg_report_schedule_guard();

-- ---------------------------------------------------------------- 2. report_schedule_recipient (users only)
CREATE TABLE app.report_schedule_recipient (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  schedule_id uuid NOT NULL,
  user_id uuid NOT NULL,
  added_by uuid NOT NULL,
  added_at timestamptz DEFAULT now() NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  removed_reason text CHECK (removed_reason IS NULL OR removed_reason IN ('recipient_inactive','access_lost','removed_by_owner')),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT pk_report_schedule_recipient PRIMARY KEY (org_id, id);
-- removed exactly with when and why; a person is named for an owner removal, the job removes with no person
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT ck_report_schedule_recipient_removed CHECK (
  (removed_at IS NULL) = (removed_reason IS NULL)
  AND (removed_by IS NULL OR removed_at IS NOT NULL)
  AND (removed_reason IS DISTINCT FROM 'removed_by_owner' OR removed_by IS NOT NULL));
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT fk_report_schedule_recipient_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT fk_report_schedule_recipient_schedule_id FOREIGN KEY (org_id, schedule_id) REFERENCES app.report_schedule (org_id, id);
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT fk_report_schedule_recipient_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT fk_report_schedule_recipient_added_by FOREIGN KEY (org_id, added_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_schedule_recipient ADD CONSTRAINT fk_report_schedule_recipient_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live line per schedule and user
CREATE UNIQUE INDEX ux_report_schedule_recipient_live ON app.report_schedule_recipient (org_id, schedule_id, user_id) WHERE removed_at IS NULL;
CREATE INDEX ix_report_schedule_recipient_schedule_id ON app.report_schedule_recipient (org_id, schedule_id);
CREATE INDEX ix_report_schedule_recipient_user_id ON app.report_schedule_recipient (org_id, user_id);
CREATE INDEX ix_report_schedule_recipient_added_by ON app.report_schedule_recipient (org_id, added_by);
CREATE INDEX ix_report_schedule_recipient_removed_by ON app.report_schedule_recipient (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.report_schedule_recipient ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_schedule_recipient FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_schedule_recipient AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_schedule_recipient FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.report_schedule_recipient TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.report_schedule_recipient FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_schedule_recipient FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_schedule_recipient FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_schedule_recipient FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'schedule_id', 'user_id', 'added_by', 'added_at', 'created_at', 'created_by');

-- a recipient line is never edited: only the removal is written, once (WW001, labelled). Fires after tg_immutable_keys.
CREATE FUNCTION app.tg_report_schedule_recipient_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','removed_at','removed_by','removed_reason'];
BEGIN
  IF (OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
        IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']))
     OR (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'Schedule recipient %: a recipient line is never edited; it is removed once', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_schedule_recipient_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_report_schedule_recipient_guard BEFORE UPDATE ON app.report_schedule_recipient
  FOR EACH ROW EXECUTE FUNCTION app.tg_report_schedule_recipient_guard();

-- ---------------------------------------------------------------- 3. report_schedule_run (the claim row, D26)
CREATE TABLE app.report_schedule_run (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  schedule_id uuid NOT NULL,
  period_key text CHECK (period_key ~ '^[0-9]{4}-[0-9A-Za-z:-]{2,27}$') NOT NULL,
  status text DEFAULT 'claimed' CHECK (status IN ('claimed','completed','failed')) NOT NULL,
  attempt smallint DEFAULT 1 CHECK (attempt BETWEEN 1 AND 2) NOT NULL,
  claimed_at timestamptz DEFAULT now() NOT NULL,
  finished_at timestamptz,
  recipient_count integer DEFAULT 0 CHECK (recipient_count >= 0) NOT NULL,
  delivered_count integer DEFAULT 0 CHECK (delivered_count >= 0) NOT NULL,
  skipped_count integer DEFAULT 0 CHECK (skipped_count >= 0) NOT NULL,
  failed_count integer DEFAULT 0 CHECK (failed_count >= 0) NOT NULL,
  error_type text CHECK (error_type IS NULL OR error_type ~ '^[A-Za-z][A-Za-z0-9_.]{1,79}$'),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.report_schedule_run ADD CONSTRAINT pk_report_schedule_run PRIMARY KEY (org_id, id);
-- the claim: one run per schedule and period (INSERT ... ON CONFLICT ON CONSTRAINT uq_report_schedule_run_period DO NOTHING)
ALTER TABLE app.report_schedule_run ADD CONSTRAINT uq_report_schedule_run_period UNIQUE (org_id, schedule_id, period_key);
-- finished exactly when no longer claimed; a failed run names its error type (the type only, never content)
ALTER TABLE app.report_schedule_run ADD CONSTRAINT ck_report_schedule_run_finished CHECK (
  (status = 'claimed') = (finished_at IS NULL) AND (status <> 'failed' OR error_type IS NOT NULL));
ALTER TABLE app.report_schedule_run ADD CONSTRAINT ck_report_schedule_run_counts CHECK (
  delivered_count + skipped_count + failed_count <= recipient_count);
ALTER TABLE app.report_schedule_run ADD CONSTRAINT fk_report_schedule_run_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_schedule_run ADD CONSTRAINT fk_report_schedule_run_schedule_id FOREIGN KEY (org_id, schedule_id) REFERENCES app.report_schedule (org_id, id);
-- the run history of a schedule, newest first (the claim constraint's index covers the schedule_id key)
CREATE INDEX ix_report_schedule_run_schedule ON app.report_schedule_run (org_id, schedule_id, claimed_at DESC);
-- the stale-claim sweep
CREATE INDEX ix_report_schedule_run_open ON app.report_schedule_run (org_id, claimed_at) WHERE status = 'claimed';
ALTER TABLE app.report_schedule_run ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_schedule_run FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_schedule_run AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_schedule_run FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.report_schedule_run TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.report_schedule_run FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_schedule_run FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_schedule_run FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_schedule_run FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'schedule_id', 'period_key', 'created_at', 'created_by');

-- claimed > completed | failed; claimed > claimed (a stale claim re-claimed); failed > claimed once (attempt + 1); a completed run
-- never changes (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_report_schedule_run_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'completed' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Schedule run % is completed; it never changes', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_schedule_run_final';
  END IF;
  IF (OLD.status = 'failed' AND (NEW.status <> 'claimed' OR NEW.attempt <> OLD.attempt + 1))
     OR (OLD.status = 'claimed' AND NEW.attempt <> OLD.attempt) THEN
    RAISE EXCEPTION 'Schedule run %: % to % (attempt % to %) is not a permitted change', OLD.id, OLD.status, NEW.status, OLD.attempt, NEW.attempt
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_schedule_run_transition';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_report_schedule_run_guard BEFORE UPDATE ON app.report_schedule_run
  FOR EACH ROW EXECUTE FUNCTION app.tg_report_schedule_run_guard();

-- ---------------------------------------------------------------- 4. report_delivery (append-only, retention 400 days)
CREATE TABLE app.report_delivery (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  schedule_id uuid,
  run_id uuid,
  recipient_user_id uuid NOT NULL,
  saved_report_id uuid,
  dashboard_id uuid,
  period_key text CHECK (period_key IS NULL OR period_key ~ '^[0-9]{4}-[0-9A-Za-z:-]{2,27}$'),
  method text CHECK (method IS NULL OR method IN ('in_app','email_enqueued','csv_file')),
  status text CHECK (status IN ('delivered','skipped_inactive','skipped_no_access','failed')) NOT NULL,
  reason_code text CHECK (reason_code IS NULL OR reason_code IN ('recipient_inactive','access_lost','no_source_access',
    'schedule_retired','source_retired','file_failed','export_too_large')),
  row_count integer CHECK (row_count IS NULL OR row_count >= 0),
  content_hash text CHECK (content_hash IS NULL OR content_hash ~ '^[0-9a-f]{64}$'),
  file_id uuid,
  cost_included boolean DEFAULT false NOT NULL,
  notification_id uuid,
  delivered_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.report_delivery ADD CONSTRAINT pk_report_delivery PRIMARY KEY (org_id, id);
-- a run row names its schedule; a "Send now" (RPT-21 recorded send) names neither
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_run CHECK (run_id IS NULL OR schedule_id IS NOT NULL);
-- the content delivered: exactly one saved report or one dashboard
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_source CHECK (num_nonnulls(saved_report_id, dashboard_id) = 1);
-- a reason exactly when not delivered, and the reason matches the status
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_reason CHECK (
  (status = 'delivered' AND reason_code IS NULL)
  OR (status = 'skipped_inactive' AND reason_code = 'recipient_inactive')
  OR (status = 'skipped_no_access' AND reason_code IN ('access_lost','no_source_access'))
  OR (status = 'failed' AND reason_code IN ('schedule_retired','source_retired','file_failed','export_too_large')));
-- a delivered row names its method, row count and content hash; a CSV delivery names its stored file, no other row does
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_delivered CHECK (
  status <> 'delivered' OR (method IS NOT NULL AND row_count IS NOT NULL AND content_hash IS NOT NULL
    AND (method = 'csv_file') = (file_id IS NOT NULL)));
-- a skipped row holds no content at all (RPT-03-AC4)
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_skipped_empty CHECK (
  status NOT IN ('skipped_inactive','skipped_no_access')
  OR (row_count IS NULL AND content_hash IS NULL AND file_id IS NULL AND notification_id IS NULL AND NOT cost_included));
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_file CHECK (file_id IS NULL OR method = 'csv_file');
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_schedule_id FOREIGN KEY (org_id, schedule_id) REFERENCES app.report_schedule (org_id, id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_run_id FOREIGN KEY (org_id, run_id) REFERENCES app.report_schedule_run (org_id, id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_recipient_user_id FOREIGN KEY (org_id, recipient_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_saved_report_id FOREIGN KEY (org_id, saved_report_id) REFERENCES app.saved_report (org_id, id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_dashboard_id FOREIGN KEY (org_id, dashboard_id) REFERENCES app.dashboard (org_id, id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_file_id FOREIGN KEY (org_id, file_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.report_delivery ADD CONSTRAINT fk_report_delivery_notification_id FOREIGN KEY (org_id, notification_id) REFERENCES app.notification (org_id, id);
-- a retried run delivers nothing twice: one row per run, recipient and method (a skipped row has no method)
CREATE UNIQUE INDEX ux_report_delivery_once ON app.report_delivery (org_id, run_id, recipient_user_id, coalesce(method, '-')) WHERE run_id IS NOT NULL;
-- the log of a schedule, newest first (also the schedule_id key's index)
CREATE INDEX ix_report_delivery_schedule ON app.report_delivery (org_id, schedule_id, delivered_at DESC) WHERE schedule_id IS NOT NULL;
CREATE INDEX ix_report_delivery_run_id ON app.report_delivery (org_id, run_id) WHERE run_id IS NOT NULL;
-- "Delivered to me" (also the recipient_user_id key's index)
CREATE INDEX ix_report_delivery_recipient ON app.report_delivery (org_id, recipient_user_id, delivered_at DESC);
CREATE INDEX ix_report_delivery_saved_report_id ON app.report_delivery (org_id, saved_report_id) WHERE saved_report_id IS NOT NULL;
CREATE INDEX ix_report_delivery_dashboard_id ON app.report_delivery (org_id, dashboard_id) WHERE dashboard_id IS NOT NULL;
CREATE INDEX ix_report_delivery_file_id ON app.report_delivery (org_id, file_id) WHERE file_id IS NOT NULL;
CREATE INDEX ix_report_delivery_notification_id ON app.report_delivery (org_id, notification_id) WHERE notification_id IS NOT NULL;
-- the retention stamp sweep
CREATE INDEX ix_report_delivery_purge ON app.report_delivery (org_id, created_at);
ALTER TABLE app.report_delivery ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_delivery FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_delivery AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_delivery FROM PUBLIC;
GRANT SELECT, INSERT ON app.report_delivery TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.report_delivery FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_delivery FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_delivery FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5. webhook_subscription (PLT-30, C-09)
CREATE TABLE app.webhook_subscription (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 120) NOT NULL,
  service_account_id uuid NOT NULL,
  event_types text[] CHECK (cardinality(event_types) BETWEEN 1 AND 6 AND event_types <@ ARRAY['workorder.closed','request.created',
    'pm.overdue','kpi.alert','workorder.created','workorder.status_changed']::text[]) NOT NULL,
  site_ids uuid[] CHECK (site_ids IS NULL OR (cardinality(site_ids) BETWEEN 1 AND 100 AND array_position(site_ids, NULL) IS NULL)),
  target_url text CHECK (target_url IS NULL OR (char_length(target_url) BETWEEN 9 AND 2048 AND target_url !~ '[[:space:]]')),
  secret_protected bytea CHECK (secret_protected IS NULL OR octet_length(secret_protected) BETWEEN 16 AND 2048),
  secret_last4 text CHECK (secret_last4 ~ '^[A-Za-z0-9]{4}$') NOT NULL,
  secret_version integer DEFAULT 1 CHECK (secret_version >= 1) NOT NULL,
  replay_window_seconds integer DEFAULT 300 CHECK (replay_window_seconds BETWEEN 1 AND 86400) NOT NULL,
  retry_limit integer DEFAULT 5 CHECK (retry_limit BETWEEN 1 AND 20) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','paused','revoked')) NOT NULL,
  paused_reason text CHECK (paused_reason IS NULL OR char_length(btrim(paused_reason)) BETWEEN 1 AND 1000),
  revoked_at timestamptz,
  revoked_by uuid,
  revoke_reason text CHECK (revoke_reason IS NULL OR char_length(btrim(revoke_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.webhook_subscription ADD CONSTRAINT pk_webhook_subscription PRIMARY KEY (org_id, id);
-- paused exactly with a reason
ALTER TABLE app.webhook_subscription ADD CONSTRAINT ck_webhook_subscription_paused CHECK ((state = 'paused') = (paused_reason IS NOT NULL));
-- revoked exactly with when, who and why
ALTER TABLE app.webhook_subscription ADD CONSTRAINT ck_webhook_subscription_revoked CHECK (
  (state = 'revoked') = (revoked_at IS NOT NULL)
  AND (revoked_at IS NULL) = (revoked_by IS NULL) AND (revoked_at IS NULL) = (revoke_reason IS NULL));
-- the protected secret exists exactly while the subscription is not revoked (revoke destroys it)
ALTER TABLE app.webhook_subscription ADD CONSTRAINT ck_webhook_subscription_secret CHECK ((state = 'revoked') = (secret_protected IS NULL));
ALTER TABLE app.webhook_subscription ADD CONSTRAINT fk_webhook_subscription_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.webhook_subscription ADD CONSTRAINT fk_webhook_subscription_service_account_id FOREIGN KEY (org_id, service_account_id) REFERENCES app.service_account (org_id, id);
ALTER TABLE app.webhook_subscription ADD CONSTRAINT fk_webhook_subscription_revoked_by FOREIGN KEY (org_id, revoked_by) REFERENCES app.app_user (org_id, id);
-- the name is unique among non-revoked subscriptions, ignoring case and outer spaces (409 webhook_name_taken)
CREATE UNIQUE INDEX ux_webhook_subscription_name ON app.webhook_subscription (org_id, lower(btrim(name))) WHERE state <> 'revoked';
-- the subscriptions of a service account (the pull endpoint's read; also the service_account_id key's index)
CREATE INDEX ix_webhook_subscription_service_account ON app.webhook_subscription (org_id, service_account_id, state);
CREATE INDEX ix_webhook_subscription_state ON app.webhook_subscription (org_id, state);
CREATE INDEX ix_webhook_subscription_revoked_by ON app.webhook_subscription (org_id, revoked_by) WHERE revoked_by IS NOT NULL;
ALTER TABLE app.webhook_subscription ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.webhook_subscription FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.webhook_subscription AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.webhook_subscription FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.webhook_subscription TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.webhook_subscription FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.webhook_subscription FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.webhook_subscription FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.webhook_subscription FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'service_account_id', 'created_at', 'created_by');

-- a revocation is final; a new secret (rotation) moves secret_version up by exactly one, and the version never moves without a
-- new secret (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_webhook_subscription_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'revoked' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Webhook subscription % is revoked; a revocation is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_webhook_subscription_revoked_final';
  END IF;
  IF NEW.state <> 'revoked' AND (
       (NEW.secret_protected IS DISTINCT FROM OLD.secret_protected AND NEW.secret_version <> OLD.secret_version + 1)
       OR (NEW.secret_protected IS NOT DISTINCT FROM OLD.secret_protected AND NEW.secret_version <> OLD.secret_version)) THEN
    RAISE EXCEPTION 'Webhook subscription %: a new secret moves secret_version up by one, and only a new secret does', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_webhook_subscription_rotation';
  END IF;
  IF NEW.state = 'revoked' AND NEW.secret_version <> OLD.secret_version THEN
    RAISE EXCEPTION 'Webhook subscription %: a revocation keeps the last secret_version', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_webhook_subscription_rotation';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_webhook_subscription_guard BEFORE UPDATE ON app.webhook_subscription
  FOR EACH ROW EXECUTE FUNCTION app.tg_webhook_subscription_guard();

-- ---------------------------------------------------------------- 6. webhook_event (append-only signed outbox, retention 90 days)
CREATE TABLE app.webhook_event (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subscription_id uuid NOT NULL,
  seq bigint CHECK (seq >= 1) NOT NULL,
  event_type text CHECK (event_type IN ('workorder.closed','request.created','pm.overdue','kpi.alert',
    'workorder.created','workorder.status_changed')) NOT NULL,
  source_ref text CHECK (char_length(source_ref) BETWEEN 1 AND 200) NOT NULL,
  site_id uuid,
  subject_kind text CHECK (subject_kind ~ '^[a-z][a-z_]{1,39}$') NOT NULL,
  subject_id uuid NOT NULL,
  occurred_at timestamptz NOT NULL,
  payload jsonb CHECK (jsonb_typeof(payload) = 'object') NOT NULL,
  payload_sha256 text CHECK (payload_sha256 ~ '^[0-9a-f]{64}$') NOT NULL,
  signature text CHECK (signature ~ '^t=[0-9]{1,12},v1=[0-9a-f]{64}$') NOT NULL,
  signed_at timestamptz DEFAULT now() NOT NULL,
  secret_version integer CHECK (secret_version >= 1) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.webhook_event ADD CONSTRAINT pk_webhook_event PRIMARY KEY (org_id, id);
-- the payload is thin: at most 4 KB
ALTER TABLE app.webhook_event ADD CONSTRAINT ck_webhook_event_payload_size CHECK (octet_length(payload::text) <= 4096);
-- seq is unique per subscription (the pull order; also the subscription_id key's index)
ALTER TABLE app.webhook_event ADD CONSTRAINT uq_webhook_event_seq UNIQUE (org_id, subscription_id, seq);
-- one event per subscription, type and source (a repeated or parallel fan-out inserts nothing: 23505 = already emitted)
ALTER TABLE app.webhook_event ADD CONSTRAINT uq_webhook_event_source UNIQUE (org_id, subscription_id, event_type, source_ref);
ALTER TABLE app.webhook_event ADD CONSTRAINT fk_webhook_event_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.webhook_event ADD CONSTRAINT fk_webhook_event_subscription_id FOREIGN KEY (org_id, subscription_id) REFERENCES app.webhook_subscription (org_id, id);
ALTER TABLE app.webhook_event ADD CONSTRAINT fk_webhook_event_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
CREATE INDEX ix_webhook_event_site_id ON app.webhook_event (org_id, site_id) WHERE site_id IS NOT NULL;
-- the retention stamp sweep
CREATE INDEX ix_webhook_event_purge ON app.webhook_event (org_id, created_at);
ALTER TABLE app.webhook_event ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.webhook_event FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.webhook_event AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.webhook_event FROM PUBLIC;
GRANT SELECT, INSERT ON app.webhook_event TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.webhook_event FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.webhook_event FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.webhook_event FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 7. webhook_delivery_log (append-only, retention 400 days)
CREATE TABLE app.webhook_delivery_log (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subscription_id uuid NOT NULL,
  outcome text CHECK (outcome IN ('served','acknowledged','withheld_scope','withheld_site','suppressed_paused',
    'suppressed_sandbox','suppressed_push_unavailable','dead','requeued')) NOT NULL,
  event_seq bigint CHECK (event_seq IS NULL OR event_seq >= 1),
  from_seq bigint CHECK (from_seq IS NULL OR from_seq >= 0),
  to_seq bigint CHECK (to_seq IS NULL OR to_seq >= 0),
  event_count integer DEFAULT 0 CHECK (event_count >= 0) NOT NULL,
  attempt_no integer CHECK (attempt_no IS NULL OR attempt_no >= 1),
  service_account_id uuid,
  api_key_id uuid,
  requeued_by uuid,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 3 AND 500),
  http_status smallint CHECK (http_status IS NULL OR http_status BETWEEN 100 AND 599),
  at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT pk_webhook_delivery_log PRIMARY KEY (org_id, id);
-- a range names both ends, in order
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT ck_webhook_delivery_log_range CHECK (
  (from_seq IS NULL) = (to_seq IS NULL) AND (to_seq IS NULL OR to_seq >= from_seq));
-- a requeue names the event, the person and the reason
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT ck_webhook_delivery_log_requeued CHECK (
  outcome <> 'requeued' OR (event_seq IS NOT NULL AND requeued_by IS NOT NULL AND reason IS NOT NULL));
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT fk_webhook_delivery_log_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT fk_webhook_delivery_log_subscription_id FOREIGN KEY (org_id, subscription_id) REFERENCES app.webhook_subscription (org_id, id);
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT fk_webhook_delivery_log_service_account_id FOREIGN KEY (org_id, service_account_id) REFERENCES app.service_account (org_id, id);
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT fk_webhook_delivery_log_api_key_id FOREIGN KEY (org_id, api_key_id) REFERENCES app.api_key (org_id, id);
ALTER TABLE app.webhook_delivery_log ADD CONSTRAINT fk_webhook_delivery_log_requeued_by FOREIGN KEY (org_id, requeued_by) REFERENCES app.app_user (org_id, id);
-- the Delivery log tab, newest first (also the subscription_id key's index)
CREATE INDEX ix_webhook_delivery_log_subscription ON app.webhook_delivery_log (org_id, subscription_id, at DESC);
-- the attempts of one event (dead-event detection)
CREATE INDEX ix_webhook_delivery_log_event ON app.webhook_delivery_log (org_id, subscription_id, event_seq) WHERE event_seq IS NOT NULL;
CREATE INDEX ix_webhook_delivery_log_service_account_id ON app.webhook_delivery_log (org_id, service_account_id) WHERE service_account_id IS NOT NULL;
CREATE INDEX ix_webhook_delivery_log_api_key_id ON app.webhook_delivery_log (org_id, api_key_id) WHERE api_key_id IS NOT NULL;
CREATE INDEX ix_webhook_delivery_log_requeued_by ON app.webhook_delivery_log (org_id, requeued_by) WHERE requeued_by IS NOT NULL;
-- the retention stamp sweep
CREATE INDEX ix_webhook_delivery_log_purge ON app.webhook_delivery_log (org_id, created_at);
ALTER TABLE app.webhook_delivery_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.webhook_delivery_log FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.webhook_delivery_log AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.webhook_delivery_log FROM PUBLIC;
GRANT SELECT, INSERT ON app.webhook_delivery_log TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.webhook_delivery_log FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.webhook_delivery_log FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.webhook_delivery_log FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 8. webhook_cursor
CREATE TABLE app.webhook_cursor (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subscription_id uuid NOT NULL,
  last_seq bigint DEFAULT 0 CHECK (last_seq >= 0) NOT NULL,
  last_served_seq bigint DEFAULT 0 CHECK (last_served_seq >= 0) NOT NULL,
  last_acked_seq bigint DEFAULT 0 CHECK (last_acked_seq >= 0) NOT NULL,
  audit_seq_emitted bigint DEFAULT 0 CHECK (audit_seq_emitted >= 0) NOT NULL,
  last_poll_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.webhook_cursor ADD CONSTRAINT pk_webhook_cursor PRIMARY KEY (org_id, id);
-- one cursor per subscription (also the subscription_id key's index)
ALTER TABLE app.webhook_cursor ADD CONSTRAINT uq_webhook_cursor_subscription UNIQUE (org_id, subscription_id);
-- nothing is served or acknowledged beyond the last allocated seq
ALTER TABLE app.webhook_cursor ADD CONSTRAINT ck_webhook_cursor_bounds CHECK (last_served_seq <= last_seq AND last_acked_seq <= last_seq);
ALTER TABLE app.webhook_cursor ADD CONSTRAINT fk_webhook_cursor_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.webhook_cursor ADD CONSTRAINT fk_webhook_cursor_subscription_id FOREIGN KEY (org_id, subscription_id) REFERENCES app.webhook_subscription (org_id, id);
ALTER TABLE app.webhook_cursor ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.webhook_cursor FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.webhook_cursor AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.webhook_cursor FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.webhook_cursor TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.webhook_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.webhook_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.webhook_cursor FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.webhook_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'subscription_id', 'created_at', 'created_by');

-- forward only: no position ever moves back (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_webhook_cursor_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.last_seq < OLD.last_seq OR NEW.last_served_seq < OLD.last_served_seq OR NEW.last_acked_seq < OLD.last_acked_seq
     OR NEW.audit_seq_emitted < OLD.audit_seq_emitted THEN
    RAISE EXCEPTION 'Webhook cursor %: a cursor only moves forward', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_webhook_cursor_forward';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_webhook_cursor_guard BEFORE UPDATE ON app.webhook_cursor
  FOR EACH ROW EXECUTE FUNCTION app.tg_webhook_cursor_guard();

-- ---------------------------------------------------------------- 9. onboarding_progress (PLT-54, A10)
CREATE TABLE app.onboarding_progress (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','done')) NOT NULL,
  chosen_kinds text[] DEFAULT '{}'::text[] CHECK (chosen_kinds <@ ARRAY['asset_classes','locations','assets','parts','vendors']::text[]) NOT NULL,
  skips jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(skips) = 'object') NOT NULL,
  current_step smallint DEFAULT 1 CHECK (current_step BETWEEN 1 AND 7) NOT NULL,
  started_by uuid NOT NULL,
  completed_at timestamptz,
  completed_by uuid,
  reset_at timestamptz,
  reset_by uuid,
  reset_reason text CHECK (reset_reason IS NULL OR char_length(btrim(reset_reason)) BETWEEN 3 AND 300),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.onboarding_progress ADD CONSTRAINT pk_onboarding_progress PRIMARY KEY (org_id, id);
-- ONE row per organization (409 onboarding_sequence_exists)
ALTER TABLE app.onboarding_progress ADD CONSTRAINT uq_onboarding_progress_org UNIQUE (org_id);
-- the per-kind skip choices are at most 4 KB
ALTER TABLE app.onboarding_progress ADD CONSTRAINT ck_onboarding_progress_skips_size CHECK (octet_length(skips::text) <= 4096);
-- done exactly with when and who
ALTER TABLE app.onboarding_progress ADD CONSTRAINT ck_onboarding_progress_done CHECK (
  (state = 'done') = (completed_at IS NOT NULL) AND (completed_at IS NULL) = (completed_by IS NULL));
-- a reset names when, who and why
ALTER TABLE app.onboarding_progress ADD CONSTRAINT ck_onboarding_progress_reset CHECK (
  (reset_at IS NULL) = (reset_by IS NULL) AND (reset_at IS NULL) = (reset_reason IS NULL));
ALTER TABLE app.onboarding_progress ADD CONSTRAINT fk_onboarding_progress_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.onboarding_progress ADD CONSTRAINT fk_onboarding_progress_started_by FOREIGN KEY (org_id, started_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.onboarding_progress ADD CONSTRAINT fk_onboarding_progress_completed_by FOREIGN KEY (org_id, completed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.onboarding_progress ADD CONSTRAINT fk_onboarding_progress_reset_by FOREIGN KEY (org_id, reset_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_onboarding_progress_started_by ON app.onboarding_progress (org_id, started_by);
CREATE INDEX ix_onboarding_progress_completed_by ON app.onboarding_progress (org_id, completed_by) WHERE completed_by IS NOT NULL;
CREATE INDEX ix_onboarding_progress_reset_by ON app.onboarding_progress (org_id, reset_by) WHERE reset_by IS NOT NULL;
ALTER TABLE app.onboarding_progress ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.onboarding_progress FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.onboarding_progress AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.onboarding_progress FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.onboarding_progress TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.onboarding_progress FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.onboarding_progress FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.onboarding_progress FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.onboarding_progress FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'started_by', 'created_at', 'created_by');

-- a done record changes only by an administrator reset to draft with a new reset (when, who, why) (WW001, labelled).
CREATE FUNCTION app.tg_onboarding_progress_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'done' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by'])
     AND NOT (NEW.state = 'draft' AND NEW.reset_at IS DISTINCT FROM OLD.reset_at AND NEW.reset_at IS NOT NULL) THEN
    RAISE EXCEPTION 'Onboarding % is done; only a reset to draft with a reason changes it', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_onboarding_progress_done_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_onboarding_progress_guard BEFORE UPDATE ON app.onboarding_progress
  FOR EACH ROW EXECUTE FUNCTION app.tg_onboarding_progress_guard();

-- ---------------------------------------------------------------- 10. platform.organization.org_kind (PLT-32, D19, A8)
ALTER TABLE platform.organization ADD COLUMN org_kind text DEFAULT 'production' NOT NULL;
ALTER TABLE platform.organization ADD COLUMN sandbox_parent_org_id uuid;
ALTER TABLE platform.organization ADD COLUMN sandbox_seed_state text;
ALTER TABLE platform.organization ADD COLUMN sandbox_last_reset_at timestamptz;
ALTER TABLE platform.organization ADD CONSTRAINT ck_organization_org_kind CHECK (org_kind IN ('production','sandbox')) NOT VALID;
ALTER TABLE platform.organization VALIDATE CONSTRAINT ck_organization_org_kind;
-- the sandbox columns are null on a production organization; a sandbox always has a seed state and is never its own parent
ALTER TABLE platform.organization ADD CONSTRAINT ck_organization_sandbox_fields CHECK (
  (sandbox_seed_state IS NULL OR sandbox_seed_state IN ('seeding','ready','resetting','reset_failed'))
  AND (org_kind = 'sandbox' OR (sandbox_parent_org_id IS NULL AND sandbox_seed_state IS NULL AND sandbox_last_reset_at IS NULL))
  AND (org_kind <> 'sandbox' OR sandbox_seed_state IS NOT NULL)
  AND (sandbox_parent_org_id IS NULL OR sandbox_parent_org_id <> id)) NOT VALID;
ALTER TABLE platform.organization VALIDATE CONSTRAINT ck_organization_sandbox_fields;
ALTER TABLE platform.organization ADD CONSTRAINT fk_organization_sandbox_parent_org_id FOREIGN KEY (sandbox_parent_org_id) REFERENCES platform.organization (id);
CREATE INDEX ix_organization_sandbox_parent_org_id ON platform.organization (sandbox_parent_org_id) WHERE sandbox_parent_org_id IS NOT NULL;
CREATE INDEX ix_organization_org_kind ON platform.organization (org_kind) WHERE org_kind = 'sandbox';

-- org_kind and the parent are set once at provisioning (WW003); a sandbox is made for a production organization only (WW001)
CREATE FUNCTION platform.tg_organization_kind_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'UPDATE' AND (NEW.org_kind IS DISTINCT FROM OLD.org_kind OR NEW.sandbox_parent_org_id IS DISTINCT FROM OLD.sandbox_parent_org_id) THEN
    RAISE EXCEPTION 'organization %: org_kind and sandbox_parent_org_id are set once', OLD.id
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_organization_org_kind_immutable';
  END IF;
  IF TG_OP = 'INSERT' AND NEW.sandbox_parent_org_id IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM platform.organization p WHERE p.id = NEW.sandbox_parent_org_id AND p.org_kind = 'production') THEN
    RAISE EXCEPTION 'organization %: a sandbox is made for a production organization', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_organization_sandbox_parent';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_organization_kind_guard BEFORE INSERT OR UPDATE ON platform.organization
  FOR EACH ROW EXECUTE FUNCTION platform.tg_organization_kind_guard();
GRANT SELECT (org_kind, sandbox_parent_org_id, sandbox_seed_state, sandbox_last_reset_at) ON platform.organization TO ww_operator;
GRANT INSERT (org_kind, sandbox_parent_org_id, sandbox_seed_state, sandbox_last_reset_at) ON platform.organization TO ww_operator;
GRANT UPDATE (sandbox_seed_state, sandbox_last_reset_at) ON platform.organization TO ww_operator;
GRANT SELECT (org_kind, sandbox_seed_state) ON platform.organization TO ww_app;

-- ---------------------------------------------------------------- 11. lifecycle kinds and the outbox status (A8)
ALTER TABLE platform.tenant_lifecycle_event DROP CONSTRAINT tenant_lifecycle_event_event_kind_check;
ALTER TABLE platform.tenant_lifecycle_event ADD CONSTRAINT tenant_lifecycle_event_event_kind_check CHECK (event_kind IN (
  'created','suspended','reactivated','offboard_started','export_delivered','purged',
  'sandbox_created','sandbox_reset')) NOT VALID;
ALTER TABLE platform.tenant_lifecycle_event VALIDATE CONSTRAINT tenant_lifecycle_event_event_kind_check;
ALTER TABLE app.outbox_message DROP CONSTRAINT outbox_message_status_check;
ALTER TABLE app.outbox_message ADD CONSTRAINT outbox_message_status_check CHECK (status IN (
  'pending','sending','sent','retrying','dead',
  'suppressed')) NOT VALID;
ALTER TABLE app.outbox_message VALIDATE CONSTRAINT outbox_message_status_check;

-- ---------------------------------------------------------------- 12. BI read-only access (RPT-24, A1)
-- the NOLOGIN role (the bootstrap step creates it as superuser; created here only when the migrating role may create roles)
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ww_reporting') THEN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = current_user AND (rolsuper OR rolcreaterole)) THEN
      CREATE ROLE ww_reporting NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
    ELSE
      RAISE EXCEPTION 'M072: role ww_reporting is missing; run the bootstrap step (superuser) before migrating' USING ERRCODE = '42704';
    END IF;
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ww_reporting' AND (rolsuper OR rolbypassrls OR rolcanlogin)) THEN
    RAISE EXCEPTION 'M072: role ww_reporting must be NOLOGIN, not a superuser and not BYPASSRLS' USING ERRCODE = '42501';
  END IF;
END $$;

-- the registry of BI login roles (installation-level, not tenant data: outside the tenant schemas the export reads; no grant to
-- any application role; read only through bi_org_for_role)
CREATE TABLE reporting.bi_login (
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  role_oid oid NOT NULL,
  role_name text CHECK (char_length(role_name) BETWEEN 1 AND 63) NOT NULL,
  org_id uuid NOT NULL,
  revoked_at timestamptz,
  revoked_by text CHECK (revoked_by IS NULL OR char_length(revoked_by) BETWEEN 1 AND 63),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by text CHECK (char_length(created_by) BETWEEN 1 AND 63) NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by text CHECK (char_length(updated_by) BETWEEN 1 AND 63) NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE reporting.bi_login ADD CONSTRAINT pk_bi_login PRIMARY KEY (id);
ALTER TABLE reporting.bi_login ADD CONSTRAINT ck_bi_login_revoked CHECK ((revoked_at IS NULL) = (revoked_by IS NULL));
ALTER TABLE reporting.bi_login ADD CONSTRAINT fk_bi_login_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
-- one live registration per database role (keyed by oid: a dropped and re-created role of the same name is not registered)
CREATE UNIQUE INDEX ux_bi_login_role ON reporting.bi_login (role_oid) WHERE revoked_at IS NULL;
CREATE INDEX ix_bi_login_org_id ON reporting.bi_login (org_id);
-- FORCE RLS (defence in depth); the only policy is the owner's (the register functions and the SECURITY DEFINER lookup run as
-- ww_owner); no application role holds any grant, so ww_app, ww_operator and ww_reporting never read it
ALTER TABLE reporting.bi_login ENABLE ROW LEVEL SECURITY;
ALTER TABLE reporting.bi_login FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_owner_registry ON reporting.bi_login AS PERMISSIVE FOR ALL TO ww_owner USING (true) WITH CHECK (true);
REVOKE ALL ON reporting.bi_login FROM PUBLIC;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON reporting.bi_login FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON reporting.bi_login FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON reporting.bi_login FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- the registered organization of a BI role: an active, installed-mode organization, answered only for the session's own role
-- or a role the session is a member of (so one BI login cannot learn another's organization).
CREATE FUNCTION reporting.bi_org_for_role(p_role name) RETURNS uuid LANGUAGE sql STABLE SECURITY DEFINER
  SET search_path = pg_catalog, pg_temp AS $$
  SELECT b.org_id
  FROM reporting.bi_login b
  JOIN pg_catalog.pg_roles r ON r.oid = b.role_oid AND r.rolname = p_role
  JOIN platform.organization o ON o.id = b.org_id AND o.status = 'active' AND o.deployment_mode = 'installed'
  WHERE b.revoked_at IS NULL
    AND (p_role = session_user OR pg_catalog.pg_has_role(session_user, p_role, 'MEMBER'))
$$;
REVOKE ALL ON FUNCTION reporting.bi_org_for_role(name) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION reporting.bi_org_for_role(name) TO ww_reporting;

-- the organization registered for current_user (NULL when unregistered: fail closed). The policies call it as an InitPlan.
CREATE FUNCTION reporting.current_bi_org() RETURNS uuid LANGUAGE sql STABLE AS $$
  SELECT reporting.bi_org_for_role(current_user)
$$;
REVOKE ALL ON FUNCTION reporting.current_bi_org() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION reporting.current_bi_org() TO ww_reporting;

-- registers a BI login role to one organization (the owner or a superuser only; installed mode only, RS8)
CREATE FUNCTION reporting.register_bi_login(p_role name, p_org_id uuid) RETURNS uuid LANGUAGE plpgsql AS $$
DECLARE r pg_catalog.pg_roles%ROWTYPE; o platform.organization%ROWTYPE; existing reporting.bi_login%ROWTYPE; new_id uuid;
BEGIN
  SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = p_role;
  IF NOT FOUND THEN
    RAISE EXCEPTION 'register_bi_login: role % does not exist', p_role USING ERRCODE = '42704';
  END IF;
  IF r.rolsuper OR r.rolbypassrls OR r.rolcreaterole OR NOT r.rolcanlogin
     OR p_role IN ('ww_owner','ww_app','ww_operator','ww_reporting')
     OR NOT pg_catalog.pg_has_role(p_role, 'ww_reporting', 'MEMBER')
     OR pg_catalog.pg_has_role(p_role, 'ww_app', 'MEMBER') OR pg_catalog.pg_has_role(p_role, 'ww_owner', 'MEMBER')
     OR pg_catalog.pg_has_role(p_role, 'ww_operator', 'MEMBER') THEN
    RAISE EXCEPTION 'register_bi_login: % must be a LOGIN role, a member of ww_reporting only, not a superuser and not BYPASSRLS', p_role
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_bi_login_role';
  END IF;
  SELECT * INTO o FROM platform.organization WHERE id = p_org_id;
  IF NOT FOUND THEN
    RAISE EXCEPTION 'register_bi_login: organization % does not exist', p_org_id USING ERRCODE = 'WW001', CONSTRAINT = 'fk_bi_login_org_id';
  END IF;
  IF o.deployment_mode <> 'installed' THEN
    RAISE EXCEPTION 'register_bi_login: BI views are offered in installed mode only' USING ERRCODE = 'WW001', CONSTRAINT = 'ck_bi_login_installed_only';
  END IF;
  SELECT * INTO existing FROM reporting.bi_login WHERE role_oid = r.oid AND revoked_at IS NULL;
  IF FOUND THEN
    IF existing.org_id <> p_org_id THEN
      RAISE EXCEPTION 'register_bi_login: % is registered to another organization; unregister it first', p_role
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_bi_login_one_org';
    END IF;
    RETURN existing.id;
  END IF;
  new_id := uuidv7();
  INSERT INTO reporting.bi_login (id, role_oid, role_name, org_id, created_by, updated_by)
    VALUES (new_id, r.oid, p_role, p_org_id, session_user, session_user);
  RETURN new_id;
END $$;
REVOKE ALL ON FUNCTION reporting.register_bi_login(name, uuid) FROM PUBLIC;

-- ends the registration of a BI login role (the owner or a superuser only); the row is kept (no delete)
CREATE FUNCTION reporting.unregister_bi_login(p_role name) RETURNS boolean LANGUAGE plpgsql AS $$
DECLARE n integer;
BEGIN
  UPDATE reporting.bi_login b SET revoked_at = now(), revoked_by = session_user, updated_by = session_user, row_version = b.row_version + 1
  WHERE b.revoked_at IS NULL AND b.role_oid = (SELECT oid FROM pg_catalog.pg_roles WHERE rolname = p_role);
  GET DIAGNOSTICS n = ROW_COUNT;
  RETURN n > 0;
END $$;
REVOKE ALL ON FUNCTION reporting.unregister_bi_login(name) FROM PUBLIC;

GRANT USAGE ON SCHEMA app TO ww_reporting;
GRANT USAGE ON SCHEMA reporting TO ww_reporting;

-- read policies for ww_reporting (FOR SELECT only; keyed to the registered organization, never to app.org_id)
CREATE POLICY ww_bi_read ON app.work_order AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.pm_cycle AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.pm_instance AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.asset AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.asset_status_event AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.location_closure AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.site AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.kpi_definition AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
CREATE POLICY ww_bi_read ON app.kpi_definition_version AS PERMISSIVE FOR SELECT TO ww_reporting USING (org_id = (SELECT reporting.current_bi_org()));
-- a KPI snapshot is readable only for a KPI that needs no cost (RS1: a cost figure never reaches a BI login). The needs_cost flag
-- is read by reporting.bi_kpi_cost_free (SECURITY DEFINER, owner ww_owner) so the flag column itself is not granted to
-- ww_reporting; the function reads app.kpi_definition through the owner policy ww_owner_bi_lookup, which is live only when the
-- SESSION belongs to a ww_reporting member (a BI login calling the function); a plain ww_owner session (the migrator) still sees
-- no tenant rows. No session parameter is involved, so neither app.org_id nor any other SET widens it.
CREATE POLICY ww_owner_bi_lookup ON app.kpi_definition AS PERMISSIVE FOR SELECT TO ww_owner USING (
  pg_catalog.pg_has_role(session_user, 'ww_reporting', 'MEMBER'));
CREATE FUNCTION reporting.bi_kpi_cost_free(p_org_id uuid, p_kpi_definition_id uuid) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER
  SET search_path = pg_catalog, pg_temp AS $$
  SELECT EXISTS (SELECT 1 FROM app.kpi_definition d WHERE d.org_id = p_org_id AND d.id = p_kpi_definition_id AND NOT d.needs_cost)
$$;
REVOKE ALL ON FUNCTION reporting.bi_kpi_cost_free(uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION reporting.bi_kpi_cost_free(uuid, uuid) TO ww_reporting;
CREATE POLICY ww_bi_read ON app.kpi_snapshot AS PERMISSIVE FOR SELECT TO ww_reporting USING (
  org_id = (SELECT reporting.current_bi_org()) AND reporting.bi_kpi_cost_free(org_id, kpi_definition_id));

-- column grants: ids, codes, status, dates, flags and counts only (no cost, personal, free-text or audit column)
GRANT SELECT (org_id, id, number, site_id, location_id, type_id, priority_id, status, safety_flag, planned_work, broke_into_schedule,
  source, request_id, parent_work_order_id, pm_schedule_id, pm_cycle_id, project_id, generated, imported, kpi_excluded, due_date,
  scheduled_start, scheduled_end, estimated_hours, first_completed_at, last_completed_at, first_closed_at, last_closed_at, reopen_count)
  ON app.work_order TO ww_reporting;
GRANT SELECT (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, hard_max_local_date,
  original_due_local_date, generated_local_date, work_order_id, completed_local_date, outcome, regulated, planned_flag, frozen_flag,
  break_in_flag, finding_level, grace_days_applied, late_days, reschedule_count, reopen_count, skip_state, kpi_definition_version,
  hard_max_breached_at)
  ON app.pm_cycle TO ww_reporting;
GRANT SELECT (org_id, id, asset_id, site_id) ON app.pm_instance TO ww_reporting;
GRANT SELECT (org_id, id, tag, short_code, asset_class_id, location_id, parent_asset_id, criticality_level_id, safety_critical, status,
  install_date, retired_at, is_catch_all, measuring_instrument)
  ON app.asset TO ww_reporting;
GRANT SELECT (org_id, id, asset_id, from_status, to_status, reason_value_id, effective_at, location_id_at_time, supersedes_event_id,
  source, work_order_id)
  ON app.asset_status_event TO ww_reporting;
GRANT SELECT (org_id, ancestor_id, descendant_id, depth) ON app.location_closure TO ww_reporting;
GRANT SELECT (org_id, id) ON app.site TO ww_reporting;
GRANT SELECT (org_id, id, code, family, unit, direction, grain) ON app.kpi_definition TO ww_reporting;
GRANT SELECT (org_id, id, kpi_definition_id, version_no) ON app.kpi_definition_version TO ww_reporting;
GRANT SELECT (org_id, id, kpi_definition_id, kpi_definition_version_id, scope_kind, site_id, period_kind, period_start, period_end,
  value, numerator, denominator, reason_code, excluded_count, not_available_count, computed_at, supersedes_id)
  ON app.kpi_snapshot TO ww_reporting;

-- the five BI views (security_invoker: the BI login's own policies and column grants apply; organization-wide, RS8)
CREATE VIEW reporting.bi_work_orders WITH (security_invoker = true) AS
SELECT w.org_id, w.id, w.number, w.site_id, w.location_id, w.type_id, w.priority_id, w.status, w.safety_flag, w.planned_work,
  w.broke_into_schedule, w.source, w.request_id, w.parent_work_order_id, w.pm_schedule_id, w.pm_cycle_id, w.project_id, w.generated,
  w.imported, w.kpi_excluded, w.due_date, w.scheduled_start, w.scheduled_end, w.estimated_hours, w.first_completed_at,
  w.last_completed_at, w.first_closed_at, w.last_closed_at, w.reopen_count
FROM app.work_order w
WHERE w.org_id = (SELECT reporting.current_bi_org());

CREATE VIEW reporting.bi_pm_cycles WITH (security_invoker = true) AS
SELECT c.org_id, c.id, c.pm_schedule_id, c.instance_id, i.asset_id, i.site_id, c.cycle_key, c.trigger_kind, c.due_local_date,
  c.hard_max_local_date, c.original_due_local_date, c.generated_local_date, c.work_order_id, c.completed_local_date, c.outcome,
  c.regulated, c.planned_flag, c.frozen_flag, c.break_in_flag, c.finding_level, c.grace_days_applied, c.late_days,
  c.reschedule_count, c.reopen_count, c.skip_state, c.kpi_definition_version, c.hard_max_breached_at
FROM app.pm_cycle c
JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
WHERE c.org_id = (SELECT reporting.current_bi_org());

CREATE VIEW reporting.bi_assets WITH (security_invoker = true) AS
SELECT a.org_id, a.id, a.tag, a.short_code, a.asset_class_id, a.location_id, st.site_id, a.parent_asset_id, a.criticality_level_id,
  a.safety_critical, a.status, a.install_date, a.retired_at, a.is_catch_all, a.measuring_instrument
FROM app.asset a
LEFT JOIN LATERAL (
  SELECT c.ancestor_id AS site_id FROM app.location_closure c JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
  WHERE c.org_id = a.org_id AND c.descendant_id = a.location_id ORDER BY c.depth LIMIT 1) st ON true
WHERE a.org_id = (SELECT reporting.current_bi_org());

-- one row per out-of-service interval (the R3 Downtime dataset's interval rule: a superseded event never counts; an open interval
-- has no end and its hours run to now)
CREATE VIEW reporting.bi_downtime WITH (security_invoker = true) AS
SELECT e.org_id, e.id, e.asset_id, st.site_id, e.effective_at AS started_at, rt.effective_at AS ended_at,
  round((extract(epoch FROM (coalesce(rt.effective_at, now()) - e.effective_at)) / 3600.0)::numeric, 2) AS hours,
  e.source, e.work_order_id, e.reason_value_id, rt.id AS return_event_id
FROM app.asset_status_event e
JOIN app.asset a ON a.org_id = e.org_id AND a.id = e.asset_id
LEFT JOIN LATERAL (
  SELECT n.id, n.effective_at FROM app.asset_status_event n
  WHERE n.org_id = e.org_id AND n.asset_id = e.asset_id AND n.from_status = 'out_of_service' AND n.effective_at > e.effective_at
    AND NOT EXISTS (SELECT 1 FROM app.asset_status_event x WHERE x.org_id = n.org_id AND x.supersedes_event_id = n.id)
  ORDER BY n.effective_at LIMIT 1) rt ON true
LEFT JOIN LATERAL (
  SELECT c.ancestor_id AS site_id FROM app.location_closure c JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
  WHERE c.org_id = e.org_id AND c.descendant_id = coalesce(e.location_id_at_time, a.location_id) ORDER BY c.depth LIMIT 1) st ON true
WHERE e.to_status = 'out_of_service'
  AND NOT EXISTS (SELECT 1 FROM app.asset_status_event x WHERE x.org_id = e.org_id AND x.supersedes_event_id = e.id)
  AND e.org_id = (SELECT reporting.current_bi_org());

-- the snapshots of KPIs that need no cost (the ww_bi_read policy of app.kpi_snapshot), with the definition code and version
-- (the value as stored, never recomputed)
CREATE VIEW reporting.bi_kpi_snapshots WITH (security_invoker = true) AS
SELECT s.org_id, s.id, d.code AS kpi_code, d.family, d.unit, d.direction, s.kpi_definition_id, s.kpi_definition_version_id,
  v.version_no AS definition_version, s.scope_kind, s.site_id, s.period_kind, s.period_start, s.period_end, s.value, s.numerator,
  s.denominator, s.reason_code, s.excluded_count, s.not_available_count, s.computed_at AS as_of, s.supersedes_id,
  NOT EXISTS (SELECT 1 FROM app.kpi_snapshot n WHERE n.org_id = s.org_id AND n.supersedes_id = s.id) AS is_current
FROM app.kpi_snapshot s
JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id
JOIN app.kpi_definition_version v ON v.org_id = s.org_id AND v.id = s.kpi_definition_version_id
WHERE s.org_id = (SELECT reporting.current_bi_org());

REVOKE ALL ON reporting.bi_work_orders, reporting.bi_pm_cycles, reporting.bi_assets, reporting.bi_downtime, reporting.bi_kpi_snapshots FROM PUBLIC;
GRANT SELECT ON reporting.bi_work_orders, reporting.bi_pm_cycles, reporting.bi_assets, reporting.bi_downtime, reporting.bi_kpi_snapshots TO ww_reporting;
