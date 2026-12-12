-- M055 (Run 4 round R7, automation: PLT-55, PLT-56, PLT-57, PLT-58, PLT-59, PLT-60, PLT-61; Functional Spec Automation v1
-- sections 3, 4, 5, 6, 7, 11 and 13 (where the spec says "M052" it means this migration); Addendum D14; Developer fork K132,
-- which overrides the spec where it is more specific: rule states draft, enabled, disabled, retired (no "tested" state);
-- run outcomes pending, executed, skipped, throttled, loop_blocked, failed, dry_run). Additive only; M001-M054 are not
-- edited (constraints and triggers of earlier tables are dropped and re-added under the same name with every earlier value
-- kept; no earlier function is edited). Nothing is deleted.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, tg_bump_row_version, tg_reject_truncate, tg_immutable_keys, the common audit
-- columns, an index on every foreign key. Online-only administration surfaces (the M046 Clocks precedent): no client_time
-- or device_id. No DELETE grant on rule, rule version, cursor or engine state (tg_reject_delete, WW002). The run log
-- (automation_run, automation_run_action) is purge-supported through the retention engine only: ww_app holds DELETE and
-- rules.tg_guard_retention_delete (M001) refuses every DELETE (WW002) unless the session names a purge record of an
-- approved purge policy of the type, the run's stamp is eligible and expired and no legal hold covers it (the M035
-- app.work_request pattern; RetentionService deletes the action rows first through "follows").
-- 1. app.numbering_sequence.applies_to gains 'automation_rule' (the rule code, default "R-" + 4 digits, never reused; the
--    sequence row is seeded by the configuration baseline, not here).
-- 2. app.automation_rule (spec 4.1; K132): code unique per organization, immutable; name 3 to 120, unique among non-retired
--    rules of the organization ignoring case (ux_automation_rule_name_live); description up to 1000; priority 0 to 9999
--    (evaluation order: priority, created_at, id); state draft | enabled | disabled | retired (tg_a_automation_rule_state,
--    WW001: inserted draft, or disabled for an imported rule; draft > enabled | disabled | retired, enabled > disabled |
--    retired, disabled > enabled | retired; retired is terminal and content-frozen). current_version (>= 1, never
--    decreases) and enabled_version (null until the first enable; <= current_version) name versions of THIS rule through
--    deferred keys (fk_automation_rule_current_version, fk_automation_rule_enabled_version; checked at commit, so a new rule
--    and its version 1 are written in one transaction in either order). site_ids uuid[]: null = organization-wide (the
--    service requires the all-sites grant), else at least one site, no null, no duplicate, each a site of the organization
--    (tg_a_automation_rule_state, 23503). site_ids is a push-on-change copy of the current version's site_ids (one owner:
--    the version; ctrg_automation_rule_scope_current, deferred, WW001). The enable snapshot (K137): enabled_at, enabled_by
--    (a user of the organization) and enabled_snapshot (jsonb object: the enabler's verbs and sites at enable time) are set
--    together with enabled_version and change ONLY when the rule enters Enabled, or when an enabled rule's enabled_version
--    moves to the current version (enable again after an edit, K136: the old enabled version keeps running until then);
--    every enable writes a NEW enabled_at. An edit of an enabled rule (a new version) leaves enabled_version unchanged.
--    needs_attention with its reason (spec E15) set together; template_code (the starter template, 1 to 60). Retired:
--    retired_at and retired_by set exactly when retired. Retained, never purged.
-- 3. app.automation_rule_version (spec 4.2; K132): INSERT-ONLY (ww_app SELECT and INSERT; tg_reject_update, WW001).
--    version 1..n contiguous per rule (tg_a_automation_rule_version_insert, WW001: the next number; a retired rule takes no
--    new version), unique (uq_automation_rule_version_version). trigger_event (1 to 120, an AutomationTriggerEvents code: the
--    registry is code, checked by the service and a structural test); conditions jsonb array of objects {field, op, value}
--    with op one of eq, ne, in, not_in, gt, gte, lt, lte, is_null, is_not_null (AND only; the field allow-list is the
--    service's); actions jsonb array of 1 to 3 objects whose kind is notify, assign, set_field or create_work_order (no
--    webhook, no status change, no script: refused here too, 23514); cooldown_minutes >= 0; include_imports (default false);
--    site_ids (the scope snapshot of the version, same shape as the rule's); change_note 1 to 500. Retained, never purged.
-- 4. app.automation_run (spec 4.3; K132, K136, K139): one row per match. APPEND-ONLY EXCEPT the progress of a pending run
--    (tg_a_automation_run_state, WW001): outcome pending, executed, skipped, throttled, loop_blocked, failed or dry_run.
--    Only a pending run changes, and only in outcome (pending > executed | failed, once), reason_code, attempts (never
--    down), next_attempt_at, started_at, finished_at, error_text and result; every other outcome is inserted final and
--    never changes. A run leaves pending only when none of its actions is still pending; executed needs no failed action.
--    rule_id + rule_version name the version that ran (fk_automation_run_rule_version); rule_code is the snapshot shown
--    after a rename. The event: event_audit_id (+ event_audit_seq, the audit row's per-organization sequence; no foreign
--    key: audit.audit_event is partitioned by occurred_at) or synthetic_event_id (the deterministic id of a synthetic event,
--    1 to 200), exactly one, except a dry run on a chosen record and the engine note, which have none. Idempotency: one
--    non-dry-run run per (rule, event) (ux_automation_run_event, 23505). caused_by_run_id: the run whose action produced
--    the event, a run of the organization (checked at insert, 23503; no foreign key, so the purge of a parent run never
--    blocks on a younger child); depth 0 without a parent, parent depth + 1 with one; chain_rule_ids (no null) holds the
--    parent's chain and the parent's rule. A rule never executes on a chain that contains itself: a pending or executed
--    run's rule is not in chain_rule_ids (WW001, the database backstop of K136); loop_blocked has reason self_chain (its
--    rule IS in the chain) or depth_cap (the cap is rule data, the service's). reason_code is one of the named codes:
--    skipped and loop_blocked and throttled and failed need one, executed and pending have none; throttled is tenant_cap
--    or rule_cap. THE ENGINE NOTE (K136 kill switch): rule_id null exactly for the one note row per pause period:
--    outcome skipped, reason engine_paused, pause_period_at = the engine state's paused_at, unique per period
--    (ux_automation_run_pause_note). A dry run (outcome dry_run) has no parent, no actions table rows (the would-be actions
--    are in result) and takes no idempotency slot. error_text 1 to 500 (never a recipient address, CSE-17); result jsonb.
--    finished_at is null exactly while pending. Purge-supported (record type automation_run, after
--    automation.engine runlog_retention_days, platform default policy seeded by SystemSeeder). A run whose action
--    created a work order is referenced by work_order.created_by_rule_run_id: the engine does not stamp such a run (an
--    unstamped record is never eligible), so it is kept with the order.
-- 5. app.automation_run_action (spec 4.4; K132): one row per action of a run, unique (org_id, run_id, action_index)
--    (uq_automation_run_action_index, the idempotency key: a restart resumes at the first pending action and never repeats
--    a done one), action_index 0 to 2, kind as on the version, state pending > done | failed | skipped (once; final rows
--    never change, tg_a_automation_run_action_state, WW001). Rows are written and changed only while the run is pending
--    (the run row is read FOR SHARE) and never for a dry run. While pending: attempts (never down), error_text, result,
--    dedupe_key (the notification dedupe key, 1 to 300), started_at; finished_at is null exactly while pending.
--    Purge-supported, following its run (record type automation_run_action follows automation_run on run_id).
-- 6. app.automation_cursor (K132; spec 6.1): the audit event cursor, one row per organization (uq_automation_cursor_org).
--    No 'automation_events' kind or cursor column exists on app.background_job_record (M007: job_kind, status, related_id
--    only), so a small table. last_audit_seq (>= 0) never goes down (WW001); last_audit_id, last_audit_occurred_at and
--    last_cycle_at are bookkeeping. The audit chain head is locked FOR UPDATE by every audit write, so seq order is commit
--    order and a seq cursor misses nothing.
-- 7. app.automation_engine_state (K132, K136; spec 6.8): the tenant kill switch, one row per organization
--    (uq_automation_engine_state_org). paused with paused_at, paused_by (a user of the organization) and pause_reason set
--    whenever paused; resumed_at, resumed_by, resume_reason set together. tg_a_automation_engine_state (WW001): a pause
--    (false > true) writes a NEW paused_at with who and why; a resume (true > false) writes a NEW resumed_at with who and
--    why; the pause fields change only on a pause, the resume fields only on a resume. Kept as a table rather than a
--    tenant_configuration column so the row version of the switch is not bumped by unrelated settings saves.
-- 8. app.work_order (REUSE; K132, K135): source gains 'rule' (work_order_source_check re-added under its own name with every
--    M030 value kept, NOT VALID then validated); created_by_rule_run_id uuid (fk_work_order_created_by_rule_run_id ->
--    automation_run, same organization); ck_work_order_rule_provenance: source 'rule' exactly when created_by_rule_run_id is
--    set. tg_immutable_keys re-created with every M047 column and created_by_rule_run_id (written at INSERT only, WW003).
--    tg_work_order_closed_freeze (whole-row compare) seals the new column with the rest of a closed order.
-- Not here, by design: the audit provenance of a rule action needs no new column (PLT-22): audit.audit_event.actor_kind
-- already accepts 'rule' (M046) and the run id is carried in the existing hashed columns request_id (the actor context's
-- RequestId = the run id) and client_operation_key ("automation_run:<run id>"); the ai_* provenance columns stay reserved
-- for AI (AIF-04). The permission area automation (view, create, edit, enable, administer) is already in system-seed.json;
-- platform.permission.area has no value CHECK and 'enable' is in permission_action_check since M046: no SQL change.
-- Rule set automation.engine version 1, the notification types automation_rule_notify, automation_throttle_alert,
-- automation_run_failed, automation_engine_paused, the record types automation_rule, automation_rule_version (retained),
-- automation_run, automation_run_action (purge-supported) and the platform default retention policy of automation_run are
-- seeded by SystemSeeder (system-seed.json); the numbering row by ConfigBaseline (baseline-config.json); not here.
-- Locks: numbering_sequence is small (catalog change and one CHECK). work_order grows: one nullable column (catalog only,
-- no rewrite), the source CHECK, the provenance CHECK and the key added NOT VALID and then validated (SHARE UPDATE
-- EXCLUSIVE during each scan, writes continue; flagged: three scans of app.work_order), one partial index over no rows
-- (SHARE lock for the build; the column is null on every existing row) and the trigger re-created (brief ACCESS EXCLUSIVE,
-- no scan). The six new tables are empty.

-- ---------------------------------------------------------------- 1. numbering sequence 'automation_rule'
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request',
  'pm_schedule',
  'inspection_instance',
  'automation_rule'));

-- ---------------------------------------------------------------- shape checks of the version's jsonb (immutable helpers)
-- conditions: an array of objects with a non-empty field and a named operator (AND only; the field allow-list and the
-- values are the service's, K134)
CREATE FUNCTION app.automation_conditions_valid(c jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
  SELECT jsonb_typeof(c) = 'array'
     AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(c) e
                     WHERE jsonb_typeof(e) <> 'object'
                        OR jsonb_typeof(e -> 'field') IS DISTINCT FROM 'string'
                        OR char_length(e ->> 'field') NOT BETWEEN 1 AND 60
                        OR (e ->> 'op') IS NULL
                        OR (e ->> 'op') NOT IN ('eq','ne','in','not_in','gt','gte','lt','lte','is_null','is_not_null'))
$$;
-- actions: an array of 1 to 3 objects whose kind is one of the four actions (K135: no webhook, no status change, no script)
CREATE FUNCTION app.automation_actions_valid(a jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
  SELECT jsonb_typeof(a) = 'array'
     AND jsonb_array_length(a) BETWEEN 1 AND 3
     AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(a) e
                     WHERE jsonb_typeof(e) <> 'object'
                        OR (e ->> 'kind') IS NULL
                        OR (e ->> 'kind') NOT IN ('notify','assign','set_field','create_work_order'))
$$;
-- M001 revokes EXECUTE on new functions from PUBLIC (default privileges): the application role evaluates these checks (and the site
-- check below, called from the rule and version triggers) when it writes, so it needs EXECUTE; nothing else is granted
GRANT EXECUTE ON FUNCTION app.automation_conditions_valid(jsonb) TO ww_app;
GRANT EXECUTE ON FUNCTION app.automation_actions_valid(jsonb) TO ww_app;

-- ---------------------------------------------------------------- 2. automation_rule
CREATE TABLE app.automation_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (char_length(code) BETWEEN 1 AND 30) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 3 AND 120) NOT NULL,
  description text CHECK (description IS NULL OR char_length(description) BETWEEN 1 AND 1000),
  priority integer DEFAULT 100 CHECK (priority BETWEEN 0 AND 9999) NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','enabled','disabled','retired')) NOT NULL,
  current_version integer DEFAULT 1 CHECK (current_version >= 1) NOT NULL,
  enabled_version integer CHECK (enabled_version IS NULL OR enabled_version >= 1),
  enabled_at timestamptz,
  enabled_by uuid,
  enabled_snapshot jsonb CHECK (enabled_snapshot IS NULL OR jsonb_typeof(enabled_snapshot) = 'object'),
  site_ids uuid[],
  needs_attention boolean DEFAULT false NOT NULL,
  needs_attention_reason text CHECK (needs_attention_reason IS NULL OR char_length(btrim(needs_attention_reason)) BETWEEN 1 AND 300),
  template_code text CHECK (template_code IS NULL OR char_length(template_code) BETWEEN 1 AND 60),
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.automation_rule ADD CONSTRAINT pk_automation_rule PRIMARY KEY (org_id, id);
-- the rule code (R-0007) is unique per organization and never reused
ALTER TABLE app.automation_rule ADD CONSTRAINT uq_automation_rule_code UNIQUE (org_id, code);
-- null = organization-wide; otherwise at least one site, no null element
ALTER TABLE app.automation_rule ADD CONSTRAINT ck_automation_rule_sites CHECK (
  site_ids IS NULL OR (cardinality(site_ids) >= 1 AND array_position(site_ids, NULL) IS NULL));
-- the enable snapshot is written with the enabled version; an enabled rule has one; a draft was never enabled; the
-- enabled version is a version the rule has
ALTER TABLE app.automation_rule ADD CONSTRAINT ck_automation_rule_enabled CHECK (
  ((enabled_version IS NULL) = (enabled_at IS NULL)) AND ((enabled_version IS NULL) = (enabled_by IS NULL))
  AND ((enabled_version IS NULL) = (enabled_snapshot IS NULL))
  AND (state <> 'enabled' OR enabled_version IS NOT NULL)
  AND (state <> 'draft' OR enabled_version IS NULL)
  AND (enabled_version IS NULL OR enabled_version <= current_version));
-- needs attention exactly with its reason
ALTER TABLE app.automation_rule ADD CONSTRAINT ck_automation_rule_attention CHECK (needs_attention = (needs_attention_reason IS NOT NULL));
-- retired exactly when the retirement is recorded
ALTER TABLE app.automation_rule ADD CONSTRAINT ck_automation_rule_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL) AND (retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.automation_rule ADD CONSTRAINT fk_automation_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.automation_rule ADD CONSTRAINT fk_automation_rule_enabled_by FOREIGN KEY (org_id, enabled_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.automation_rule ADD CONSTRAINT fk_automation_rule_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the name is unique among the organization's live rules, ignoring case (a retired rule frees its name)
CREATE UNIQUE INDEX ux_automation_rule_name_live ON app.automation_rule (org_id, lower(btrim(name))) WHERE state <> 'retired';
-- the engine: enabled rules in evaluation order
CREATE INDEX ix_automation_rule_enabled ON app.automation_rule (org_id, priority, created_at, id) WHERE state = 'enabled';
CREATE INDEX ix_automation_rule_state ON app.automation_rule (org_id, state);
CREATE INDEX ix_automation_rule_enabled_by ON app.automation_rule (org_id, enabled_by) WHERE enabled_by IS NOT NULL;
CREATE INDEX ix_automation_rule_retired_by ON app.automation_rule (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.automation_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.automation_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.automation_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.automation_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.automation_rule TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.automation_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.automation_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.automation_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.automation_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'code', 'created_at', 'created_by');

-- every site of a scope list is a site of the organization, listed once (23503 / 23514); shared by rule and version
CREATE FUNCTION app.automation_check_sites(p_org uuid, p_sites uuid[], p_what text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
  IF p_sites IS NULL THEN
    RETURN;
  END IF;
  IF cardinality(p_sites) <> (SELECT count(DISTINCT s) FROM unnest(p_sites) s) THEN
    RAISE EXCEPTION '%: a site is listed twice', p_what USING ERRCODE = '23514', CONSTRAINT = 'ck_automation_rule_sites';
  END IF;
  IF EXISTS (SELECT 1 FROM unnest(p_sites) s WHERE NOT EXISTS (SELECT 1 FROM app.site t WHERE t.org_id = p_org AND t.id = s)) THEN
    RAISE EXCEPTION '%: a site of the scope is not a site of the organization', p_what USING ERRCODE = '23503', CONSTRAINT = 'fk_automation_rule_site_ids';
  END IF;
END $$;
GRANT EXECUTE ON FUNCTION app.automation_check_sites(uuid, uuid[], text) TO ww_app;

-- spec 7.1 as amended by K132 and K136 (WW001; the service answers 409). Fires first (name order).
CREATE FUNCTION app.tg_automation_rule_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  enters_enabled boolean;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state NOT IN ('draft','disabled') THEN
      RAISE EXCEPTION 'automation rule %: a new rule is saved disabled (Draft, or Disabled when imported), not %', NEW.code, NEW.state USING ERRCODE = 'WW001';
    END IF;
    IF NEW.enabled_version IS NOT NULL THEN
      RAISE EXCEPTION 'automation rule %: a new rule has never been enabled', NEW.code USING ERRCODE = 'WW001';
    END IF;
    PERFORM app.automation_check_sites(NEW.org_id, NEW.site_ids, 'automation rule ' || NEW.code);
    RETURN NEW;
  END IF;
  IF OLD.state = 'retired' THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'automation rule % is retired and cannot change', OLD.code USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN
     ('draft>enabled','draft>disabled','draft>retired','enabled>disabled','enabled>retired','disabled>enabled','disabled>retired') THEN
    RAISE EXCEPTION 'automation rule %: % to % is not a permitted transition', OLD.code, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  IF NEW.current_version < OLD.current_version THEN
    RAISE EXCEPTION 'automation rule %: the current version never goes down', OLD.code USING ERRCODE = 'WW001';
  END IF;
  enters_enabled := NEW.state = 'enabled' AND OLD.state <> 'enabled';
  -- an enable (entering Enabled, or promoting the current version of an enabled rule) enables the CURRENT version and
  -- records a new enable moment with who and their snapshot; nothing else touches the enable fields
  IF enters_enabled OR (NEW.state = 'enabled' AND NEW.enabled_version IS DISTINCT FROM OLD.enabled_version) THEN
    IF NEW.enabled_version IS DISTINCT FROM NEW.current_version THEN
      RAISE EXCEPTION 'automation rule %: an enable enables the current version (%)', OLD.code, NEW.current_version USING ERRCODE = 'WW001';
    END IF;
    IF NEW.enabled_at IS NOT DISTINCT FROM OLD.enabled_at THEN
      RAISE EXCEPTION 'automation rule %: an enable records when it happened', OLD.code USING ERRCODE = 'WW001';
    END IF;
  ELSIF NEW.enabled_version IS DISTINCT FROM OLD.enabled_version OR NEW.enabled_at IS DISTINCT FROM OLD.enabled_at
        OR NEW.enabled_by IS DISTINCT FROM OLD.enabled_by OR NEW.enabled_snapshot IS DISTINCT FROM OLD.enabled_snapshot THEN
    RAISE EXCEPTION 'automation rule %: the enabled version and its snapshot change only on an enable', OLD.code USING ERRCODE = 'WW001';
  END IF;
  IF NEW.site_ids IS DISTINCT FROM OLD.site_ids THEN
    PERFORM app.automation_check_sites(NEW.org_id, NEW.site_ids, 'automation rule ' || OLD.code);
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_automation_rule_state BEFORE INSERT OR UPDATE ON app.automation_rule
  FOR EACH ROW EXECUTE FUNCTION app.tg_automation_rule_state();

-- ---------------------------------------------------------------- 3. automation_rule_version (insert-only)
CREATE TABLE app.automation_rule_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  rule_id uuid NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  trigger_event text CHECK (char_length(trigger_event) BETWEEN 1 AND 120) NOT NULL,
  conditions jsonb DEFAULT '[]'::jsonb NOT NULL,
  actions jsonb NOT NULL,
  cooldown_minutes integer DEFAULT 0 CHECK (cooldown_minutes >= 0) NOT NULL,
  include_imports boolean DEFAULT false NOT NULL,
  site_ids uuid[],
  change_note text CHECK (change_note IS NULL OR char_length(btrim(change_note)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.automation_rule_version ADD CONSTRAINT pk_automation_rule_version PRIMARY KEY (org_id, id);
-- one row per version number of a rule (the key the rule and the runs name a version by)
ALTER TABLE app.automation_rule_version ADD CONSTRAINT uq_automation_rule_version_version UNIQUE (org_id, rule_id, version);
-- AND-only conditions with a named operator; one to three of the four actions
ALTER TABLE app.automation_rule_version ADD CONSTRAINT ck_automation_rule_version_conditions CHECK (app.automation_conditions_valid(conditions));
ALTER TABLE app.automation_rule_version ADD CONSTRAINT ck_automation_rule_version_actions CHECK (app.automation_actions_valid(actions));
ALTER TABLE app.automation_rule_version ADD CONSTRAINT ck_automation_rule_version_sites CHECK (
  site_ids IS NULL OR (cardinality(site_ids) >= 1 AND array_position(site_ids, NULL) IS NULL));
ALTER TABLE app.automation_rule_version ADD CONSTRAINT fk_automation_rule_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.automation_rule_version ADD CONSTRAINT fk_automation_rule_version_rule_id FOREIGN KEY (org_id, rule_id) REFERENCES app.automation_rule (org_id, id);
-- rule_id is covered by uq_automation_rule_version_version
ALTER TABLE app.automation_rule_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.automation_rule_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.automation_rule_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.automation_rule_version FROM PUBLIC;
GRANT SELECT, INSERT ON app.automation_rule_version TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.automation_rule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.automation_rule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.automation_rule_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.automation_rule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'rule_id', 'version', 'created_at', 'created_by');
-- spec 4.2 (D14): an edit is a new version; a version never changes, for every role (WW001)
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.automation_rule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- versions are numbered 1..n without gaps; a retired rule takes no new version (WW001); the scope snapshot lists sites of
-- the organization. The rule row is locked FOR SHARE, so a concurrent retire waits; two concurrent edits compute the same
-- number and the second is 23505 uq_automation_rule_version_version (the service answers 412).
CREATE FUNCTION app.tg_automation_rule_version_insert() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE r_state text; r_code text; next_no integer;
BEGIN
  SELECT r.state, r.code INTO r_state, r_code FROM app.automation_rule r WHERE r.org_id = NEW.org_id AND r.id = NEW.rule_id FOR SHARE;
  IF NOT FOUND THEN
    RETURN NEW; -- the foreign key answers (23503)
  END IF;
  IF r_state = 'retired' THEN
    RAISE EXCEPTION 'automation rule % is retired and takes no new version', r_code USING ERRCODE = 'WW001';
  END IF;
  SELECT coalesce(max(v.version), 0) + 1 INTO next_no FROM app.automation_rule_version v WHERE v.org_id = NEW.org_id AND v.rule_id = NEW.rule_id;
  IF NEW.version <> next_no THEN
    RAISE EXCEPTION 'automation rule %: the next version is %, not %', r_code, next_no, NEW.version USING ERRCODE = 'WW001';
  END IF;
  PERFORM app.automation_check_sites(NEW.org_id, NEW.site_ids, 'automation rule ' || r_code || ' version ' || NEW.version);
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_automation_rule_version_insert BEFORE INSERT ON app.automation_rule_version
  FOR EACH ROW EXECUTE FUNCTION app.tg_automation_rule_version_insert();

-- the rule names versions it has (deferred: a new rule and its version 1 are one transaction, either order)
ALTER TABLE app.automation_rule ADD CONSTRAINT fk_automation_rule_current_version FOREIGN KEY (org_id, id, current_version)
  REFERENCES app.automation_rule_version (org_id, rule_id, version) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE app.automation_rule ADD CONSTRAINT fk_automation_rule_enabled_version FOREIGN KEY (org_id, id, enabled_version)
  REFERENCES app.automation_rule_version (org_id, rule_id, version) DEFERRABLE INITIALLY DEFERRED;

-- one owner per fact: the rule's site_ids is the copy of its current version's scope (checked at commit, WW001)
CREATE FUNCTION app.ctrg_automation_rule_scope_current() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE r app.automation_rule%ROWTYPE; v_sites uuid[];
BEGIN
  SELECT * INTO r FROM app.automation_rule WHERE org_id = NEW.org_id AND id = NEW.id;
  IF NOT FOUND THEN
    RETURN NULL;
  END IF;
  SELECT v.site_ids INTO v_sites FROM app.automation_rule_version v WHERE v.org_id = r.org_id AND v.rule_id = r.id AND v.version = r.current_version;
  IF NOT FOUND THEN
    RETURN NULL; -- fk_automation_rule_current_version answers (23503)
  END IF;
  IF r.site_ids IS DISTINCT FROM v_sites THEN
    RAISE EXCEPTION 'automation rule %: the rule scope must equal the scope of its current version %', r.code, r.current_version
      USING ERRCODE = 'WW001', CONSTRAINT = 'ctrg_automation_rule_scope_current';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_automation_rule_scope_current AFTER INSERT OR UPDATE ON app.automation_rule
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_automation_rule_scope_current();

-- ---------------------------------------------------------------- 4. automation_run
CREATE TABLE app.automation_run (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  rule_id uuid,
  rule_version integer CHECK (rule_version IS NULL OR rule_version >= 1),
  rule_code text CHECK (rule_code IS NULL OR char_length(rule_code) BETWEEN 1 AND 30),
  trigger_event text CHECK (trigger_event IS NULL OR char_length(trigger_event) BETWEEN 1 AND 120),
  event_audit_id uuid,
  event_audit_seq bigint CHECK (event_audit_seq IS NULL OR event_audit_seq >= 1),
  synthetic_event_id text CHECK (synthetic_event_id IS NULL OR char_length(synthetic_event_id) BETWEEN 1 AND 200),
  subject_type text CHECK (subject_type IS NULL OR char_length(subject_type) BETWEEN 1 AND 60),
  subject_id uuid,
  site_id uuid,
  outcome text CHECK (outcome IN ('pending','executed','skipped','throttled','loop_blocked','failed','dry_run')) NOT NULL,
  reason_code text CHECK (reason_code IS NULL OR reason_code IN (
    'conditions_false','engine_paused','rule_disabled','needs_attention','import_excluded','cooldown','duplicate',
    'denied_regulated','denied_safeguard','denied_scope','denied_permission',
    'tenant_cap','rule_cap','self_chain','depth_cap',
    'action_error','retry_exhausted','recipient_inactive','target_invalid')),
  caused_by_run_id uuid,
  chain_rule_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  depth integer DEFAULT 0 CHECK (depth >= 0) NOT NULL,
  attempts integer DEFAULT 0 CHECK (attempts >= 0) NOT NULL,
  next_attempt_at timestamptz,
  started_at timestamptz,
  finished_at timestamptz,
  error_text text CHECK (error_text IS NULL OR char_length(error_text) BETWEEN 1 AND 500),
  result jsonb CHECK (result IS NULL OR jsonb_typeof(result) IN ('object','array')),
  pause_period_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.automation_run ADD CONSTRAINT pk_automation_run PRIMARY KEY (org_id, id);
-- a run of a rule names the version, its code snapshot and the event code; the engine note (rule_id null) is the one row per
-- pause period: skipped, engine_paused, with the period and no event, subject or chain
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_note CHECK (
  CASE WHEN rule_id IS NULL THEN
         outcome = 'skipped' AND reason_code = 'engine_paused' AND pause_period_at IS NOT NULL AND rule_version IS NULL
         AND event_audit_id IS NULL AND synthetic_event_id IS NULL AND subject_id IS NULL AND caused_by_run_id IS NULL
       ELSE
         rule_version IS NOT NULL AND rule_code IS NOT NULL AND trigger_event IS NOT NULL AND pause_period_at IS NULL
  END);
-- the event: an audit row (with its sequence) or a synthetic event, not both; one of them except for a dry run on a chosen
-- record and the engine note
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_event CHECK (
  ((event_audit_id IS NULL) = (event_audit_seq IS NULL))
  AND NOT (event_audit_id IS NOT NULL AND synthetic_event_id IS NOT NULL)
  AND (rule_id IS NULL OR outcome = 'dry_run' OR event_audit_id IS NOT NULL OR synthetic_event_id IS NOT NULL));
-- a subject is a type and an id together
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_subject CHECK ((subject_type IS NULL) = (subject_id IS NULL));
-- the chain: no parent = depth 0 and an empty chain; a parent = depth >= 1; no null rule in the chain; a dry run is never
-- part of a chain
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_chain CHECK (
  array_position(chain_rule_ids, NULL) IS NULL
  AND ((caused_by_run_id IS NULL) = (depth = 0))
  AND (caused_by_run_id IS NOT NULL OR cardinality(chain_rule_ids) = 0)
  AND (outcome <> 'dry_run' OR caused_by_run_id IS NULL));
-- a rule never runs on a chain that contains itself (K136; the database backstop); a self-chain block names itself
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_no_self_chain CHECK (
  rule_id IS NULL OR outcome NOT IN ('pending','executed','failed') OR NOT (rule_id = ANY (chain_rule_ids)));
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_self_chain CHECK (
  reason_code IS DISTINCT FROM 'self_chain' OR (rule_id IS NOT NULL AND rule_id = ANY (chain_rule_ids)));
-- the reason of each outcome
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_reason CHECK (
  CASE outcome
    WHEN 'pending' THEN reason_code IS NULL
    WHEN 'executed' THEN reason_code IS NULL
    WHEN 'throttled' THEN reason_code IN ('tenant_cap','rule_cap')
    WHEN 'loop_blocked' THEN reason_code IN ('self_chain','depth_cap')
    WHEN 'skipped' THEN reason_code IS NOT NULL AND reason_code NOT IN ('tenant_cap','rule_cap','self_chain','depth_cap','action_error','retry_exhausted')
    WHEN 'failed' THEN reason_code IN ('action_error','retry_exhausted','recipient_inactive','target_invalid','denied_permission','denied_scope')
    ELSE true END);
-- finished exactly when not pending; the next attempt only while pending
ALTER TABLE app.automation_run ADD CONSTRAINT ck_automation_run_finished CHECK (
  ((outcome = 'pending') = (finished_at IS NULL)) AND (outcome = 'pending' OR next_attempt_at IS NULL)
  AND (finished_at IS NULL OR started_at IS NULL OR finished_at >= started_at));
ALTER TABLE app.automation_run ADD CONSTRAINT fk_automation_run_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.automation_run ADD CONSTRAINT fk_automation_run_rule_id FOREIGN KEY (org_id, rule_id) REFERENCES app.automation_rule (org_id, id);
ALTER TABLE app.automation_run ADD CONSTRAINT fk_automation_run_rule_version FOREIGN KEY (org_id, rule_id, rule_version) REFERENCES app.automation_rule_version (org_id, rule_id, version);
ALTER TABLE app.automation_run ADD CONSTRAINT fk_automation_run_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
-- idempotency (spec 2.6): one run per rule and event (the version enabled at event time ran it); dry runs and the note
-- take no slot
CREATE UNIQUE INDEX ux_automation_run_event ON app.automation_run (org_id, rule_id, (COALESCE(event_audit_id::text, synthetic_event_id)))
  WHERE rule_id IS NOT NULL AND outcome <> 'dry_run' AND (event_audit_id IS NOT NULL OR synthetic_event_id IS NOT NULL);
-- the kill switch writes ONE note row per pause period
CREATE UNIQUE INDEX ux_automation_run_pause_note ON app.automation_run (org_id, pause_period_at) WHERE rule_id IS NULL;
-- the run log and the feed: whole log by time, by rule, by outcome, by site; the per-minute caps count by time and by rule
CREATE INDEX ix_automation_run_created ON app.automation_run (org_id, created_at DESC);
CREATE INDEX ix_automation_run_rule ON app.automation_run (org_id, rule_id, created_at DESC) WHERE rule_id IS NOT NULL;
CREATE INDEX ix_automation_run_outcome ON app.automation_run (org_id, outcome, created_at DESC);
CREATE INDEX ix_automation_run_site_id ON app.automation_run (org_id, site_id, created_at DESC) WHERE site_id IS NOT NULL;
-- the cooldown per (rule, record) and the record's run history
CREATE INDEX ix_automation_run_subject ON app.automation_run (org_id, subject_id, rule_id, created_at DESC) WHERE subject_id IS NOT NULL;
-- the retry queue
CREATE INDEX ix_automation_run_retry ON app.automation_run (org_id, next_attempt_at) WHERE outcome = 'pending';
CREATE INDEX ix_automation_run_rule_version ON app.automation_run (org_id, rule_id, rule_version) WHERE rule_id IS NOT NULL;
CREATE INDEX ix_automation_run_caused_by_run_id ON app.automation_run (org_id, caused_by_run_id) WHERE caused_by_run_id IS NOT NULL;
ALTER TABLE app.automation_run ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.automation_run FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.automation_run AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.automation_run FROM PUBLIC;
-- DELETE only through the retention purge (rules.tg_guard_retention_delete, WW002 otherwise)
GRANT SELECT, INSERT, UPDATE, DELETE ON app.automation_run TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.automation_run FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.automation_run FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.automation_run FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.automation_run FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'rule_id', 'rule_version', 'created_at', 'created_by');

-- spec 7.2 as amended by K132 (WW001): append-only except the progress of a pending run. The parent run of a chain is a
-- run of the organization and the chain grows by one (23503 / WW001). Fires first (name order).
CREATE FUNCTION app.tg_automation_run_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE progress_cols text[] := ARRAY['row_version','updated_at','updated_by',
    'outcome','reason_code','attempts','next_attempt_at','started_at','finished_at','error_text','result'];
  p app.automation_run%ROWTYPE;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.caused_by_run_id IS NOT NULL THEN
      SELECT * INTO p FROM app.automation_run WHERE org_id = NEW.org_id AND id = NEW.caused_by_run_id;
      IF NOT FOUND THEN
        RAISE EXCEPTION 'automation run: the run that caused the event is not a run of the organization'
          USING ERRCODE = '23503', CONSTRAINT = 'ck_automation_run_caused_by';
      END IF;
      IF NEW.depth <> p.depth + 1 OR p.rule_id IS NULL OR NOT (NEW.chain_rule_ids @> (p.chain_rule_ids || p.rule_id)) THEN
        RAISE EXCEPTION 'automation run: the chain is the parent''s chain plus the parent''s rule, one level deeper (parent depth %)', p.depth
          USING ERRCODE = 'WW001';
      END IF;
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.outcome <> 'pending' THEN
    RAISE EXCEPTION 'automation run %: a % run is final and never changes', OLD.id, OLD.outcome USING ERRCODE = 'WW001';
  END IF;
  IF NEW.outcome NOT IN ('pending','executed','failed') THEN
    RAISE EXCEPTION 'automation run %: a pending run becomes executed or failed, not %', OLD.id, NEW.outcome USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - progress_cols) IS DISTINCT FROM (to_jsonb(OLD) - progress_cols) THEN
    RAISE EXCEPTION 'automation run %: only the progress of a pending run may change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF NEW.attempts < OLD.attempts THEN
    RAISE EXCEPTION 'automation run %: attempts never go down', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF NEW.outcome <> 'pending' THEN
    IF EXISTS (SELECT 1 FROM app.automation_run_action a WHERE a.org_id = OLD.org_id AND a.run_id = OLD.id AND a.state = 'pending') THEN
      RAISE EXCEPTION 'automation run %: an action is still pending', OLD.id USING ERRCODE = 'WW001';
    END IF;
    IF NEW.outcome = 'executed'
       AND EXISTS (SELECT 1 FROM app.automation_run_action a WHERE a.org_id = OLD.org_id AND a.run_id = OLD.id AND a.state = 'failed') THEN
      RAISE EXCEPTION 'automation run %: a run with a failed action is not executed', OLD.id USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_automation_run_state BEFORE INSERT OR UPDATE ON app.automation_run
  FOR EACH ROW EXECUTE FUNCTION app.tg_automation_run_state();

-- ---------------------------------------------------------------- 5. automation_run_action
CREATE TABLE app.automation_run_action (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  run_id uuid NOT NULL,
  action_index smallint CHECK (action_index BETWEEN 0 AND 2) NOT NULL,
  kind text CHECK (kind IN ('notify','assign','set_field','create_work_order')) NOT NULL,
  state text DEFAULT 'pending' CHECK (state IN ('pending','done','failed','skipped')) NOT NULL,
  attempts integer DEFAULT 0 CHECK (attempts >= 0) NOT NULL,
  result jsonb CHECK (result IS NULL OR jsonb_typeof(result) IN ('object','array')),
  dedupe_key text CHECK (dedupe_key IS NULL OR char_length(dedupe_key) BETWEEN 1 AND 300),
  error_text text CHECK (error_text IS NULL OR char_length(error_text) BETWEEN 1 AND 500),
  started_at timestamptz,
  finished_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.automation_run_action ADD CONSTRAINT pk_automation_run_action PRIMARY KEY (org_id, id);
-- the idempotency key of an action (run, index)
ALTER TABLE app.automation_run_action ADD CONSTRAINT uq_automation_run_action_index UNIQUE (org_id, run_id, action_index);
ALTER TABLE app.automation_run_action ADD CONSTRAINT ck_automation_run_action_finished CHECK (
  ((state = 'pending') = (finished_at IS NULL)) AND (finished_at IS NULL OR started_at IS NULL OR finished_at >= started_at));
ALTER TABLE app.automation_run_action ADD CONSTRAINT fk_automation_run_action_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.automation_run_action ADD CONSTRAINT fk_automation_run_action_run_id FOREIGN KEY (org_id, run_id) REFERENCES app.automation_run (org_id, id);
-- run_id is covered by uq_automation_run_action_index
CREATE INDEX ix_automation_run_action_pending ON app.automation_run_action (org_id, run_id) WHERE state = 'pending';
ALTER TABLE app.automation_run_action ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.automation_run_action FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.automation_run_action AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.automation_run_action FROM PUBLIC;
-- DELETE only through the retention purge, following the run (rules.tg_guard_retention_delete, WW002 otherwise)
GRANT SELECT, INSERT, UPDATE, DELETE ON app.automation_run_action TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.automation_run_action FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.automation_run_action FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.automation_run_action FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.automation_run_action FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'run_id', 'action_index', 'kind', 'created_at', 'created_by');

-- spec 4.4 as amended by K132 (WW001): written and changed only while its run is pending (never for a dry run); pending >
-- done | failed | skipped once; a final action never changes. Fires first (name order).
CREATE FUNCTION app.tg_automation_run_action_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE progress_cols text[] := ARRAY['row_version','updated_at','updated_by',
    'state','attempts','result','dedupe_key','error_text','started_at','finished_at'];
  r_outcome text;
BEGIN
  SELECT r.outcome INTO r_outcome FROM app.automation_run r WHERE r.org_id = NEW.org_id AND r.id = NEW.run_id FOR SHARE;
  IF NOT FOUND THEN
    RETURN NEW; -- the foreign key answers (23503)
  END IF;
  IF r_outcome <> 'pending' THEN
    RAISE EXCEPTION 'automation run %: actions are written only while the run is pending (it is %)', NEW.run_id, r_outcome USING ERRCODE = 'WW001';
  END IF;
  IF TG_OP = 'INSERT' THEN
    RETURN NEW;
  END IF;
  IF OLD.state <> 'pending' THEN
    RAISE EXCEPTION 'automation run % action %: a % action is final and never changes', OLD.run_id, OLD.action_index, OLD.state USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - progress_cols) IS DISTINCT FROM (to_jsonb(OLD) - progress_cols) THEN
    RAISE EXCEPTION 'automation run % action %: only the progress of a pending action may change', OLD.run_id, OLD.action_index USING ERRCODE = 'WW001';
  END IF;
  IF NEW.attempts < OLD.attempts THEN
    RAISE EXCEPTION 'automation run % action %: attempts never go down', OLD.run_id, OLD.action_index USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_automation_run_action_state BEFORE INSERT OR UPDATE ON app.automation_run_action
  FOR EACH ROW EXECUTE FUNCTION app.tg_automation_run_action_state();

-- ---------------------------------------------------------------- 6. automation_cursor
CREATE TABLE app.automation_cursor (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  last_audit_seq bigint DEFAULT 0 CHECK (last_audit_seq >= 0) NOT NULL,
  last_audit_id uuid,
  last_audit_occurred_at timestamptz,
  last_cycle_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.automation_cursor ADD CONSTRAINT pk_automation_cursor PRIMARY KEY (org_id, id);
-- one cursor per organization
ALTER TABLE app.automation_cursor ADD CONSTRAINT uq_automation_cursor_org UNIQUE (org_id);
ALTER TABLE app.automation_cursor ADD CONSTRAINT ck_automation_cursor_last CHECK ((last_audit_id IS NULL) = (last_audit_occurred_at IS NULL));
ALTER TABLE app.automation_cursor ADD CONSTRAINT fk_automation_cursor_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.automation_cursor ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.automation_cursor FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.automation_cursor AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.automation_cursor FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.automation_cursor TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.automation_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.automation_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.automation_cursor FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.automation_cursor FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('created_at', 'created_by');

-- spec 6.1 / 6.8: the cursor only moves forward (events are read once; events during a pause are dropped by moving it)
CREATE FUNCTION app.tg_automation_cursor_forward() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.last_audit_seq < OLD.last_audit_seq THEN
    RAISE EXCEPTION 'automation cursor: the audit cursor never moves back (% to %)', OLD.last_audit_seq, NEW.last_audit_seq USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_automation_cursor_forward BEFORE UPDATE ON app.automation_cursor
  FOR EACH ROW EXECUTE FUNCTION app.tg_automation_cursor_forward();

-- ---------------------------------------------------------------- 7. automation_engine_state (kill switch)
CREATE TABLE app.automation_engine_state (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  paused boolean DEFAULT false NOT NULL,
  paused_at timestamptz,
  paused_by uuid,
  pause_reason text CHECK (pause_reason IS NULL OR char_length(btrim(pause_reason)) BETWEEN 1 AND 500),
  resumed_at timestamptz,
  resumed_by uuid,
  resume_reason text CHECK (resume_reason IS NULL OR char_length(btrim(resume_reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.automation_engine_state ADD CONSTRAINT pk_automation_engine_state PRIMARY KEY (org_id, id);
-- one kill switch per organization
ALTER TABLE app.automation_engine_state ADD CONSTRAINT uq_automation_engine_state_org UNIQUE (org_id);
-- a pause records when, who and why (kept after a resume); a resume records the same, after a pause
ALTER TABLE app.automation_engine_state ADD CONSTRAINT ck_automation_engine_state_pause CHECK (
  ((paused_at IS NULL) = (paused_by IS NULL)) AND ((paused_at IS NULL) = (pause_reason IS NULL))
  AND (NOT paused OR paused_at IS NOT NULL));
ALTER TABLE app.automation_engine_state ADD CONSTRAINT ck_automation_engine_state_resume CHECK (
  ((resumed_at IS NULL) = (resumed_by IS NULL)) AND ((resumed_at IS NULL) = (resume_reason IS NULL))
  AND (resumed_at IS NULL OR paused_at IS NOT NULL));
ALTER TABLE app.automation_engine_state ADD CONSTRAINT fk_automation_engine_state_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.automation_engine_state ADD CONSTRAINT fk_automation_engine_state_paused_by FOREIGN KEY (org_id, paused_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.automation_engine_state ADD CONSTRAINT fk_automation_engine_state_resumed_by FOREIGN KEY (org_id, resumed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_automation_engine_state_paused_by ON app.automation_engine_state (org_id, paused_by) WHERE paused_by IS NOT NULL;
CREATE INDEX ix_automation_engine_state_resumed_by ON app.automation_engine_state (org_id, resumed_by) WHERE resumed_by IS NOT NULL;
ALTER TABLE app.automation_engine_state ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.automation_engine_state FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.automation_engine_state AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.automation_engine_state FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.automation_engine_state TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.automation_engine_state FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.automation_engine_state FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.automation_engine_state FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.automation_engine_state FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('created_at', 'created_by');

-- spec 6.8 (WW001): a pause writes a new pause moment with who and why; a resume a new resume moment; the pause fields
-- change only on a pause and the resume fields only on a resume (the pause moment is the key of the period's note row).
CREATE FUNCTION app.tg_automation_engine_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.resumed_at IS NOT NULL THEN
      RAISE EXCEPTION 'automation engine: a new switch has no resume' USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NOT OLD.paused AND NEW.paused THEN
    IF NEW.paused_at IS NOT DISTINCT FROM OLD.paused_at THEN
      RAISE EXCEPTION 'automation engine: a pause records when it happened' USING ERRCODE = 'WW001';
    END IF;
  ELSIF NEW.paused_at IS DISTINCT FROM OLD.paused_at OR NEW.paused_by IS DISTINCT FROM OLD.paused_by
        OR NEW.pause_reason IS DISTINCT FROM OLD.pause_reason THEN
    RAISE EXCEPTION 'automation engine: the pause changes only when the engine is paused' USING ERRCODE = 'WW001';
  END IF;
  IF OLD.paused AND NOT NEW.paused THEN
    IF NEW.resumed_at IS NULL OR NEW.resumed_at IS NOT DISTINCT FROM OLD.resumed_at THEN
      RAISE EXCEPTION 'automation engine: a resume records who, when and why' USING ERRCODE = 'WW001';
    END IF;
  ELSIF NEW.resumed_at IS DISTINCT FROM OLD.resumed_at OR NEW.resumed_by IS DISTINCT FROM OLD.resumed_by
        OR NEW.resume_reason IS DISTINCT FROM OLD.resume_reason THEN
    RAISE EXCEPTION 'automation engine: the resume changes only when the engine is resumed' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_automation_engine_state BEFORE INSERT OR UPDATE ON app.automation_engine_state
  FOR EACH ROW EXECUTE FUNCTION app.tg_automation_engine_state();

-- ---------------------------------------------------------------- 8. work_order: source 'rule' and the run that created it
ALTER TABLE app.work_order DROP CONSTRAINT work_order_source_check;
ALTER TABLE app.work_order ADD CONSTRAINT work_order_source_check CHECK (source IN ('request','manual','template','failed_step','pm','follow_up','import','rule')) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT work_order_source_check;
ALTER TABLE app.work_order ADD COLUMN created_by_rule_run_id uuid;
-- a rule-made order names its run, and only a rule-made order does
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_rule_provenance CHECK ((source = 'rule') = (created_by_rule_run_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT ck_work_order_rule_provenance;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_created_by_rule_run_id FOREIGN KEY (org_id, created_by_rule_run_id) REFERENCES app.automation_run (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_created_by_rule_run_id;
CREATE INDEX ix_work_order_created_by_rule_run_id ON app.work_order (org_id, created_by_rule_run_id) WHERE created_by_rule_run_id IS NOT NULL;
-- the run is written at INSERT only and never changes afterwards (WW003); every M047 column kept
DROP TRIGGER tg_immutable_keys ON app.work_order;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'qr_code', 'source', 'work_order_template_id', 'pm_cycle_id', 'created_by_rule_run_id', 'created_at', 'created_by');
