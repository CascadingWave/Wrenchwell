-- M046 (Run 4 round R1a: PEN-01, PMS-21, PLN-08, PLN-09, PLT-60; Functional Spec Clocks v1 sections 3, 4, 4.1, 4.2, 6, 7.3,
-- 7.5 and 13; Functional Spec Planning v1 sections 4.4 and 4.5; Run 4 Architecture Addendum D4, D14, D20, D24, D25 and
-- amendments A1, A8). Additive only; M001-M045 are not edited.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id (a row only ever
-- references rows of its own organization), RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE
-- grant, tg_bump_row_version, tg_reject_delete (WW002), tg_reject_truncate, tg_immutable_keys (id, org_id and the parent
-- keys), the common audit columns, an index on every foreign key. Online-only surfaces (Clocks spec 2.6): no client_time or
-- device_id. Nothing is deleted.
-- 1. audit.audit_event.actor_kind gains 'rule' (PLT-60, D14: an automation rule acting as a system actor; ActorKind.Rule).
--    audit_event_actor_kind_check dropped and re-added under the same name with every earlier value kept (the M035 technique:
--    the partitioned parent, the constraint reaches every partition; the re-add scans the audit rows once).
-- 2. platform.permission.action gains suspend, move, freeze, availability, generate, enable (D24 and A1: the scheduling and
--    automation verbs). permission_action_check dropped and re-added under the same name with every earlier value kept (the
--    M031 technique). The permission ROWS are seeded by SystemSeeder from system-seed.json (area_actions), not here.
-- 3. app.site_timezone_history (PLN-09, D4; Planning 4.4, Clocks 7.3): the zone in force at a site from an instant on.
--    tz_id (IANA, validated by platform.tg_valid_time_zone like app.site.time_zone), previous_tz_id, effective_from (instant),
--    reason (1 to 500), changed_by (a user of the organization; required whenever previous_tz_id is set, i.e. for every real
--    change, ck_site_timezone_history_changed_by), open_clock_count (Planning 4.4: open clocks and scheduled orders shown in
--    the warning, optional). One row per site and instant (uq_site_timezone_history_from), so ZoneAt(site, instant) has one
--    answer. APPEND-ONLY: ww_app holds SELECT and INSERT only, tg_a_site_timezone_history_frozen refuses every UPDATE for
--    every role (WW001), tg_reject_delete (WW002). Seeded here with one row per existing site: tz_id = site.time_zone,
--    previous_tz_id null, effective_from = site.created_at, reason 'Zone in force when Run 4 was installed', created_by =
--    site.created_by, changed_by = site.created_by when that id is a user of the site's organization, otherwise null (a
--    site created by the system actor during provisioning has no user behind it; spec-accuracy finding: site.created_by has
--    no key to app_user). The seed runs as the migration owner: app.site and app.app_user are FORCE RLS and their policy is
--    for ww_app only, so two temporary owner SELECT policies (ww_m046_seed) are created for the one INSERT and dropped
--    straight after; the new table's RLS is enabled after the seed. The INSERT skips sites that already have a row, so it is
--    idempotent. A site created after this migration gets its first row from the site service (Developer).
-- 4. app.business_calendar_exception (PLN-08; Planning 4.5 "calendar_exception", Clocks 7.5), additive columns: name (1 to
--    120), exclusion_kind (holiday or shutdown; only on a 'closed' row), affects (generation_and_capacity, the default, or
--    capacity_only: a capacity-only exclusion never changes date arithmetic), retired_at and retired_by (a user of the
--    organization). The existing kind column (closed, extra_working_day) is reused unchanged (spec-accuracy finding F16: the
--    spec names a NEW column "kind" for holiday/shutdown; the physical name is exclusion_kind). ck_business_calendar_exception_
--    retired: retired_at and retired_by together, and a retired row is also withdrawn (superseded_by_id = id, the Run 1
--    withdraw marker), so every Run 1 reader (SiteCalendarService "current" = superseded_by_id null) and the live unique
--    index uq_business_calendar_exception_live already treat it as gone; the date can be entered again. The existing
--    triggers (tg_bump_row_version, tg_immutable_keys on id and org_id) and the UPDATE grant let the retiring UPDATE write
--    the new columns. RETIRE WRITE: one UPDATE setting retired_at, retired_by and superseded_by_id = id (+ row_version).
-- 5. app.clock_template (PEN-01, D20; Clocks 4.1, 6.1): code (lowercase slug ^[a-z][a-z0-9_]{2,59}$, unique per org,
--    immutable), name (3 to 200), state active or retired, regulated, start_event_code (optional, 1 to 120), next_template_id
--    (a chain to another template of the organization, never itself), current_version (>= 1, never decreases), retired_at,
--    retired_by and retire_reason (all set exactly when retired, ck_clock_template_retired). tg_clock_template_state: a
--    retired template never changes again (retired is terminal, WW001); current_version never goes down (WW001).
-- 6. app.clock_template_version (Clocks 4.1; A8): one immutable row per published version. kind duration, fixed_date,
--    capped or working_days; unit days, months or working_days (working_days kind uses unit working_days, duration uses days
--    or months, ck_clock_template_version_unit); length > 0; cap_days > 0 (required for capped); cap_anchor start or
--    second_input; fixed_month 1..12 and fixed_day 1..31 (both required for fixed_date and a real day of that month, 29
--    February allowed, ck_clock_template_version_fixed); fixed_year_offset >= 0; start_day_counts, end_inclusive and roll
--    (forward, back, none) are stored on every version WITHOUT a database default (they are template data; the service
--    writes the orchestrator defaults); citation (1 to 500); effective_from / effective_to (effective_to >= effective_from);
--    warn_lead_days (integer[], each > 0, no nulls); escalation_role_id (a role of the organization); extension_max_count
--    (>= 0, default 0 = no extensions); extension_cap_days (> 0); published_by (a user), published_at, reason. NO numeric
--    default for length or cap_days (clock lengths are data, never defaults). version unique per template
--    (uq_clock_template_version_version); at most one open version per template (ux_clock_template_version_open,
--    effective_to null). FROZEN once inserted (tg_a_clock_template_version_frozen, WW001): the only UPDATE sets
--    effective_to from null to a date (when the next version is published) plus row_version, updated_at and updated_by.
--    PUBLISH WRITE ORDER (one transaction): (1) UPDATE the open version SET effective_to; (2) INSERT the new version; (3)
--    UPDATE clock_template SET current_version. Doing (2) before (1) is 23505 ux_clock_template_version_open.
-- 7. app.work_order_clock (REUSE, PMS-21; Clocks 4.2, 6.2), widened additively. rule_type minutes (the Run 3 response clock,
--    unchanged) or deadline (work_order_clock_rule_type_check re-added under the same name). New columns, all null or
--    defaulted for a response clock: clock_template_id, clock_template_version, clock_template_version_id,
--    start_event_ref (1 to 200), start_local_date, site_tz_id (1 to 64; the zone in force at start, kept by the clock),
--    second_input_local_date, due_local_date, cap_local_date, explanation (jsonb, the ComputeDue lines), link_index (>= 0,
--    default 0), chain_parent_clock_id (another clock of the organization), regulated (default false; copied from the
--    template), deadline_status (running, extended, satisfied, breached, closed, transferred), satisfied_at,
--    closed_reason_id (a value of the organization's configuration lists, "Clock close reason"), closed_reason_text (1 to
--    500), last_warned_threshold (>= 0). ck_work_order_clock_deadline: a deadline clock names its template, version id and
--    version number, start_event_ref, started_at (the start instant, the existing column), start_local_date, site_tz_id,
--    due_local_date and deadline_status; a response clock carries none of the template columns and no deadline_status; a
--    satisfied clock has satisfied_at, a closed one a reason (id or text). The version key fk_work_order_clock_clock_template
--    _version_id is (org_id, template, version id, version number), so the version row belongs to the named template and
--    carries the named number. ONE RESPONSE CLOCK PER ORDER stays: uq_work_order_clock_order (M030, UNIQUE (org_id,
--    work_order_id)) is dropped and replaced by the partial unique index ux_work_order_clock_response (WHERE rule_type =
--    'minutes'), so deadline clocks co-exist with the response clock. ux_work_order_clock_deadline_start (org_id,
--    work_order_id, clock_template_id, start_event_ref, link_index) WHERE rule_type = 'deadline' makes starts idempotent.
--    uq_work_order_clock_order_id (org_id, work_order_id, id) is the key the extension and correction rows name (a clock of
--    their own order). tg_immutable_keys is re-created with rule_type, clock_template_id, link_index, chain_parent_clock_id
--    and regulated added (a response clock never becomes a deadline clock; a clock never moves to another template, chain
--    position or regulated flag; CT3 retargets the version only). The work order child seal is unchanged: work_order_clock
--    carries no seal trigger (M030; the close stops and satisfies clocks after or with the status change).
--    NOTE for the Run 3 readers (WorkOrderClocks.cs, WorkOrderClockBreach.cs): they read "the" clock of an order with
--    SingleOrDefault(c => c.WorkOrderId == id) and breach-scan on state; with deadline rows present they must filter
--    rule_type = 'minutes' (Developer).
-- 8. app.work_order_clock_extension (Clocks 6.3, C2; DC3, DC4): status requested, approved, refused or withdrawn; requested_by,
--    requested_at, request_date (site-local), new_due_local_date, reason (1 to 1000); decided_by, decided_at and
--    decision_reason (1 to 1000). ck_work_order_clock_extension_decision: requested has no decision; approved and refused
--    name the decider and a reason; withdrawn (by the requester) has decided_at and no decider;
--    ck_work_order_clock_extension_not_requester: the decider is never the requester. One open request per clock
--    (ux_work_order_clock_extension_open). tg_work_order_clock_extension_frozen: the only UPDATE is the decision,
--    requested -> approved, refused or withdrawn, once (WW001 after it or for another move; WW003 for any other column).
--    The clock key (org_id, work_order_id, clock_id) names a clock of the same order. tg_a_work_order_child_sealed on INSERT:
--    no new request on a Closed (or imported) order; a pending request can still be withdrawn or decided after the close.
-- 9. app.work_order_clock_correction (Clocks 6.2 DC10): the wrong start replaced (old_/new_ started_at, start_local_date,
--    due_local_date), reason (1 to 1000), explanation (jsonb, the re-run ComputeDue lines), corrected_by (a user),
--    recorded_at. APPEND-ONLY: ww_app SELECT and INSERT only; tg_a_work_order_clock_correction_frozen refuses every UPDATE
--    for every role (WW001); tg_reject_delete (WW002). The clock key names a clock of the same order;
--    tg_a_work_order_child_sealed on INSERT.
-- The record types clock_template, clock_template_version, site_timezone_history, work_order_clock_extension and
-- work_order_clock_correction (never purged, D25 and Clocks 13) are registered by SystemSeeder.RegisterRecordTypesAsync
-- (system-seed.json), not here.

-- ---------------------------------------------------------------- 1. audit actor kind 'rule'
ALTER TABLE audit.audit_event DROP CONSTRAINT audit_event_actor_kind_check;
ALTER TABLE audit.audit_event ADD CONSTRAINT audit_event_actor_kind_check CHECK (actor_kind IN ('user','service_account','system_job','operator','ai','contact','rule'));

-- ---------------------------------------------------------------- 2. permission verbs (D24, A1)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable'));

-- ---------------------------------------------------------------- 3. site_timezone_history
CREATE TABLE app.site_timezone_history (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  tz_id text CHECK (char_length(tz_id) BETWEEN 1 AND 64) NOT NULL,
  previous_tz_id text CHECK (previous_tz_id IS NULL OR char_length(previous_tz_id) BETWEEN 1 AND 64),
  effective_from timestamptz NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 500) NOT NULL,
  changed_by uuid,
  open_clock_count integer CHECK (open_clock_count IS NULL OR open_clock_count >= 0),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.site_timezone_history ADD CONSTRAINT pk_site_timezone_history PRIMARY KEY (org_id, id);
-- ZoneAt(site, instant): one row per site and instant
ALTER TABLE app.site_timezone_history ADD CONSTRAINT uq_site_timezone_history_from UNIQUE (org_id, site_id, effective_from);
-- a real change (it has a previous zone) names the person; it moves to a different zone
ALTER TABLE app.site_timezone_history ADD CONSTRAINT ck_site_timezone_history_changed_by CHECK (
  (previous_tz_id IS NULL OR changed_by IS NOT NULL) AND (previous_tz_id IS NULL OR previous_tz_id <> tz_id));
ALTER TABLE app.site_timezone_history ADD CONSTRAINT fk_site_timezone_history_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.site_timezone_history ADD CONSTRAINT fk_site_timezone_history_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.site_timezone_history ADD CONSTRAINT fk_site_timezone_history_changed_by FOREIGN KEY (org_id, changed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_site_timezone_history_changed_by ON app.site_timezone_history (org_id, changed_by) WHERE changed_by IS NOT NULL;

-- the seed (item 3): one row per existing site, as the migration owner, before the new table's RLS is enabled
CREATE POLICY ww_m046_seed ON app.site AS PERMISSIVE FOR SELECT TO ww_owner USING (true);
CREATE POLICY ww_m046_seed ON app.app_user AS PERMISSIVE FOR SELECT TO ww_owner USING (true);
INSERT INTO app.site_timezone_history (org_id, id, site_id, tz_id, previous_tz_id, effective_from, reason, changed_by, created_by, updated_by)
SELECT s.org_id, uuidv7(), s.id, s.time_zone, NULL, s.created_at, 'Zone in force when Run 4 was installed', u.id, s.created_by, s.created_by
FROM app.site s
LEFT JOIN app.app_user u ON u.org_id = s.org_id AND u.id = s.created_by
WHERE NOT EXISTS (SELECT 1 FROM app.site_timezone_history h WHERE h.org_id = s.org_id AND h.site_id = s.id);
DROP POLICY ww_m046_seed ON app.site;
DROP POLICY ww_m046_seed ON app.app_user;

ALTER TABLE app.site_timezone_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.site_timezone_history FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.site_timezone_history AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.site_timezone_history FROM PUBLIC;
GRANT SELECT, INSERT ON app.site_timezone_history TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.site_timezone_history FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.site_timezone_history FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.site_timezone_history FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.site_timezone_history FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('site_id');
CREATE TRIGGER tg_valid_time_zone BEFORE INSERT ON app.site_timezone_history FOR EACH ROW EXECUTE FUNCTION platform.tg_valid_time_zone('tz_id');

-- append-only: no UPDATE by any role (WW001). Fires first (name order).
CREATE FUNCTION app.tg_site_timezone_history_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'site time zone history row % is append-only (record a new zone change)', OLD.id USING ERRCODE = 'WW001';
END $$;
CREATE TRIGGER tg_a_site_timezone_history_frozen BEFORE UPDATE ON app.site_timezone_history
  FOR EACH ROW EXECUTE FUNCTION app.tg_site_timezone_history_frozen();

-- ---------------------------------------------------------------- 4. business_calendar_exception (calendar exclusions)
ALTER TABLE app.business_calendar_exception ADD COLUMN name text CHECK (name IS NULL OR char_length(btrim(name)) BETWEEN 1 AND 120);
ALTER TABLE app.business_calendar_exception ADD COLUMN exclusion_kind text CHECK (exclusion_kind IS NULL OR exclusion_kind IN ('holiday','shutdown'));
ALTER TABLE app.business_calendar_exception ADD COLUMN affects text DEFAULT 'generation_and_capacity' CHECK (affects IN ('generation_and_capacity','capacity_only')) NOT NULL;
ALTER TABLE app.business_calendar_exception ADD COLUMN retired_at timestamptz;
ALTER TABLE app.business_calendar_exception ADD COLUMN retired_by uuid;
-- range_id (Developer, PLN-08 AC1): the dates of one multi-day exclusion (for example a shutdown 24 to 26 December) are one row per date
-- sharing a range id (uuid v7), so the range is listed, retired and audited as one; null for a single date and for Run 1 exceptions.
ALTER TABLE app.business_calendar_exception ADD COLUMN range_id uuid CHECK (range_id IS NULL OR uuid_extract_version(range_id) = 7);
-- a holiday or shutdown is a closure, never an extra working day
ALTER TABLE app.business_calendar_exception ADD CONSTRAINT ck_business_calendar_exception_exclusion_kind CHECK (exclusion_kind IS NULL OR kind = 'closed');
-- retired_at and retired_by together; a retired row is also withdrawn (superseded_by_id = id), so it is never "current"
ALTER TABLE app.business_calendar_exception ADD CONSTRAINT ck_business_calendar_exception_retired CHECK (
  (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL OR superseded_by_id IS NOT DISTINCT FROM id));
ALTER TABLE app.business_calendar_exception ADD CONSTRAINT fk_business_calendar_exception_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_business_calendar_exception_retired_by ON app.business_calendar_exception (org_id, retired_by) WHERE retired_by IS NOT NULL;
CREATE INDEX ix_business_calendar_exception_range ON app.business_calendar_exception (org_id, range_id) WHERE range_id IS NOT NULL;

-- ---------------------------------------------------------------- 5. clock_template
CREATE TABLE app.clock_template (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (code ~ '^[a-z][a-z0-9_]{2,59}$') NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 3 AND 200) NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','retired')) NOT NULL,
  regulated boolean DEFAULT false NOT NULL,
  start_event_code text CHECK (start_event_code IS NULL OR char_length(btrim(start_event_code)) BETWEEN 1 AND 120),
  next_template_id uuid,
  current_version integer DEFAULT 1 CHECK (current_version >= 1) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.clock_template ADD CONSTRAINT pk_clock_template PRIMARY KEY (org_id, id);
ALTER TABLE app.clock_template ADD CONSTRAINT uq_clock_template_code UNIQUE (org_id, code);
-- retired exactly when the retirement is recorded (who, when, why); a chain never points at itself
ALTER TABLE app.clock_template ADD CONSTRAINT ck_clock_template_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL) AND (retired_at IS NULL) = (retired_by IS NULL) AND (state = 'retired') = (retire_reason IS NOT NULL));
ALTER TABLE app.clock_template ADD CONSTRAINT ck_clock_template_next CHECK (next_template_id IS NULL OR next_template_id <> id);
ALTER TABLE app.clock_template ADD CONSTRAINT fk_clock_template_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.clock_template ADD CONSTRAINT fk_clock_template_next_template_id FOREIGN KEY (org_id, next_template_id) REFERENCES app.clock_template (org_id, id);
ALTER TABLE app.clock_template ADD CONSTRAINT fk_clock_template_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_clock_template_next_template_id ON app.clock_template (org_id, next_template_id) WHERE next_template_id IS NOT NULL;
CREATE INDEX ix_clock_template_retired_by ON app.clock_template (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.clock_template ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.clock_template FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.clock_template AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.clock_template FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.clock_template TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.clock_template FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.clock_template FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.clock_template FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.clock_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('code');

-- spec 6.1: Retired is terminal (no Retired -> Active, no change at all once retired); the current version never goes down
CREATE FUNCTION app.tg_clock_template_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'retired' THEN
    RAISE EXCEPTION 'clock template % is retired and cannot change (publish a new template)', OLD.code USING ERRCODE = 'WW001';
  END IF;
  IF NEW.current_version < OLD.current_version THEN
    RAISE EXCEPTION 'clock template %: the current version cannot go back from % to %', OLD.code, OLD.current_version, NEW.current_version USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_clock_template_state BEFORE UPDATE ON app.clock_template
  FOR EACH ROW EXECUTE FUNCTION app.tg_clock_template_state();

-- ---------------------------------------------------------------- 6. clock_template_version
CREATE TABLE app.clock_template_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  template_id uuid NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  kind text CHECK (kind IN ('duration','fixed_date','capped','working_days')) NOT NULL,
  unit text CHECK (unit IN ('days','months','working_days')) NOT NULL,
  length integer CHECK (length > 0) NOT NULL,
  cap_days integer CHECK (cap_days IS NULL OR cap_days > 0),
  cap_anchor text DEFAULT 'start' CHECK (cap_anchor IN ('start','second_input')) NOT NULL,
  fixed_month smallint CHECK (fixed_month IS NULL OR fixed_month BETWEEN 1 AND 12),
  fixed_day smallint CHECK (fixed_day IS NULL OR fixed_day BETWEEN 1 AND 31),
  fixed_year_offset smallint DEFAULT 0 CHECK (fixed_year_offset >= 0) NOT NULL,
  start_day_counts boolean NOT NULL,
  end_inclusive boolean NOT NULL,
  roll text CHECK (roll IN ('forward','back','none')) NOT NULL,
  citation text CHECK (citation IS NULL OR char_length(btrim(citation)) BETWEEN 1 AND 500),
  effective_from date NOT NULL,
  effective_to date,
  warn_lead_days integer[] DEFAULT '{}' NOT NULL,
  escalation_role_id uuid,
  extension_max_count integer DEFAULT 0 CHECK (extension_max_count >= 0) NOT NULL,
  extension_cap_days integer CHECK (extension_cap_days IS NULL OR extension_cap_days > 0),
  published_by uuid NOT NULL,
  published_at timestamptz DEFAULT now() NOT NULL,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.clock_template_version ADD CONSTRAINT pk_clock_template_version PRIMARY KEY (org_id, id);
ALTER TABLE app.clock_template_version ADD CONSTRAINT uq_clock_template_version_version UNIQUE (org_id, template_id, version);
-- the key a deadline clock names its version by (the version row of THIS template, with THIS number)
ALTER TABLE app.clock_template_version ADD CONSTRAINT uq_clock_template_version_key UNIQUE (org_id, template_id, id, version);
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_effective CHECK (effective_to IS NULL OR effective_to >= effective_from);
-- working_days counts working days; duration counts days or months; capped and fixed_date take any unit
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_unit CHECK (
  (kind <> 'working_days' OR unit = 'working_days') AND (kind <> 'duration' OR unit IN ('days','months')));
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_capped CHECK (kind <> 'capped' OR cap_days IS NOT NULL);
-- fixed month and day come together; fixed_date needs them; the day exists in that month (29 February allowed)
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_fixed CHECK (
  (fixed_month IS NULL) = (fixed_day IS NULL)
  AND (kind <> 'fixed_date' OR fixed_month IS NOT NULL)
  AND (fixed_day IS NULL OR fixed_day <= CASE WHEN fixed_month = 2 THEN 29 WHEN fixed_month IN (4,6,9,11) THEN 30 ELSE 31 END));
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_warn_lead_days CHECK (
  array_position(warn_lead_days, NULL) IS NULL AND 0 < ALL (warn_lead_days));
ALTER TABLE app.clock_template_version ADD CONSTRAINT fk_clock_template_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.clock_template_version ADD CONSTRAINT fk_clock_template_version_template_id FOREIGN KEY (org_id, template_id) REFERENCES app.clock_template (org_id, id);
ALTER TABLE app.clock_template_version ADD CONSTRAINT fk_clock_template_version_escalation_role_id FOREIGN KEY (org_id, escalation_role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.clock_template_version ADD CONSTRAINT fk_clock_template_version_published_by FOREIGN KEY (org_id, published_by) REFERENCES app.app_user (org_id, id);
-- at most one open version per template
CREATE UNIQUE INDEX ux_clock_template_version_open ON app.clock_template_version (org_id, template_id) WHERE effective_to IS NULL;
CREATE INDEX ix_clock_template_version_escalation_role_id ON app.clock_template_version (org_id, escalation_role_id) WHERE escalation_role_id IS NOT NULL;
CREATE INDEX ix_clock_template_version_published_by ON app.clock_template_version (org_id, published_by);
ALTER TABLE app.clock_template_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.clock_template_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.clock_template_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.clock_template_version FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.clock_template_version TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.clock_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.clock_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.clock_template_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.clock_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('template_id', 'version');

-- spec 4.1 / 6.1: a published version is immutable; the one UPDATE closes it (effective_to null -> a date), once (WW001)
CREATE FUNCTION app.tg_clock_template_version_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE close_cols text[] := ARRAY['effective_to','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.effective_to IS NOT NULL OR NEW.effective_to IS NULL
     OR (to_jsonb(NEW) - close_cols) IS DISTINCT FROM (to_jsonb(OLD) - close_cols) THEN
    RAISE EXCEPTION 'clock template version % is published and immutable; only its effective_to is set, once, when the next version is published', OLD.id
      USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_clock_template_version_frozen BEFORE UPDATE ON app.clock_template_version
  FOR EACH ROW EXECUTE FUNCTION app.tg_clock_template_version_frozen();

-- ---------------------------------------------------------------- 7. work_order_clock: the deadline kind
ALTER TABLE app.work_order_clock DROP CONSTRAINT work_order_clock_rule_type_check;
ALTER TABLE app.work_order_clock ADD CONSTRAINT work_order_clock_rule_type_check CHECK (rule_type IN ('minutes','deadline')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT work_order_clock_rule_type_check;
ALTER TABLE app.work_order_clock ADD COLUMN clock_template_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN clock_template_version integer CHECK (clock_template_version IS NULL OR clock_template_version >= 1);
ALTER TABLE app.work_order_clock ADD COLUMN clock_template_version_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN start_event_ref text CHECK (start_event_ref IS NULL OR char_length(btrim(start_event_ref)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_clock ADD COLUMN start_local_date date;
ALTER TABLE app.work_order_clock ADD COLUMN site_tz_id text CHECK (site_tz_id IS NULL OR char_length(site_tz_id) BETWEEN 1 AND 64);
ALTER TABLE app.work_order_clock ADD COLUMN second_input_local_date date;
ALTER TABLE app.work_order_clock ADD COLUMN due_local_date date;
ALTER TABLE app.work_order_clock ADD COLUMN cap_local_date date;
ALTER TABLE app.work_order_clock ADD COLUMN explanation jsonb;
ALTER TABLE app.work_order_clock ADD COLUMN link_index integer DEFAULT 0 CHECK (link_index >= 0) NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN chain_parent_clock_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN regulated boolean DEFAULT false NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN deadline_status text CHECK (deadline_status IS NULL OR deadline_status IN ('running','extended','satisfied','breached','closed','transferred'));
ALTER TABLE app.work_order_clock ADD COLUMN satisfied_at timestamptz;
ALTER TABLE app.work_order_clock ADD COLUMN closed_reason_id uuid;
ALTER TABLE app.work_order_clock ADD COLUMN closed_reason_text text CHECK (closed_reason_text IS NULL OR char_length(btrim(closed_reason_text)) BETWEEN 1 AND 500);
ALTER TABLE app.work_order_clock ADD COLUMN last_warned_threshold integer CHECK (last_warned_threshold IS NULL OR last_warned_threshold >= 0);
-- a deadline clock carries its template, version, start, zone, due date and status; a response clock carries none of them
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_deadline CHECK (
  (rule_type <> 'deadline' OR (clock_template_id IS NOT NULL AND clock_template_version_id IS NOT NULL AND clock_template_version IS NOT NULL
     AND start_event_ref IS NOT NULL AND started_at IS NOT NULL AND start_local_date IS NOT NULL AND site_tz_id IS NOT NULL
     AND due_local_date IS NOT NULL AND deadline_status IS NOT NULL))
  AND (rule_type <> 'minutes' OR (deadline_status IS NULL AND clock_template_id IS NULL AND clock_template_version_id IS NULL
     AND clock_template_version IS NULL AND due_local_date IS NULL))
  AND (deadline_status IS DISTINCT FROM 'satisfied' OR satisfied_at IS NOT NULL)
  AND (deadline_status IS DISTINCT FROM 'closed' OR closed_reason_id IS NOT NULL OR closed_reason_text IS NOT NULL));
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_chain CHECK (chain_parent_clock_id IS NULL OR chain_parent_clock_id <> id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_clock_template_id FOREIGN KEY (org_id, clock_template_id) REFERENCES app.clock_template (org_id, id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_clock_template_version_id FOREIGN KEY (org_id, clock_template_id, clock_template_version_id, clock_template_version)
  REFERENCES app.clock_template_version (org_id, template_id, id, version);
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_chain_parent_clock_id FOREIGN KEY (org_id, chain_parent_clock_id) REFERENCES app.work_order_clock (org_id, id);
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_closed_reason_id FOREIGN KEY (org_id, closed_reason_id) REFERENCES app.config_list_value (org_id, id);
-- the key the extension and correction rows name (a clock of their own order)
ALTER TABLE app.work_order_clock ADD CONSTRAINT uq_work_order_clock_order_id UNIQUE (org_id, work_order_id, id);
-- one RESPONSE clock per order (was uq_work_order_clock_order on every row); deadline clocks co-exist with it
ALTER TABLE app.work_order_clock DROP CONSTRAINT uq_work_order_clock_order;
CREATE UNIQUE INDEX ux_work_order_clock_response ON app.work_order_clock (org_id, work_order_id) WHERE rule_type = 'minutes';
-- DC1: a start is idempotent (template, start event, chain position)
CREATE UNIQUE INDEX ux_work_order_clock_deadline_start ON app.work_order_clock (org_id, work_order_id, clock_template_id, start_event_ref, link_index) WHERE rule_type = 'deadline';
CREATE INDEX ix_work_order_clock_clock_template_id ON app.work_order_clock (org_id, clock_template_id) WHERE clock_template_id IS NOT NULL;
CREATE INDEX ix_work_order_clock_clock_template_version_id ON app.work_order_clock (org_id, clock_template_version_id) WHERE clock_template_version_id IS NOT NULL;
CREATE INDEX ix_work_order_clock_chain_parent_clock_id ON app.work_order_clock (org_id, chain_parent_clock_id) WHERE chain_parent_clock_id IS NOT NULL;
CREATE INDEX ix_work_order_clock_closed_reason_id ON app.work_order_clock (org_id, closed_reason_id) WHERE closed_reason_id IS NOT NULL;
-- the breach and warning sweep (DC2, DC5): open deadline clocks by due date
CREATE INDEX ix_work_order_clock_deadline_open ON app.work_order_clock (org_id, due_local_date) WHERE rule_type = 'deadline' AND deadline_status IN ('running','extended','breached');
DROP TRIGGER tg_immutable_keys ON app.work_order_clock;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'rule_type', 'clock_template_id', 'link_index', 'chain_parent_clock_id', 'regulated');

-- ---------------------------------------------------------------- 8. work_order_clock_extension
CREATE TABLE app.work_order_clock_extension (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  clock_id uuid NOT NULL,
  work_order_id uuid NOT NULL,
  status text DEFAULT 'requested' CHECK (status IN ('requested','approved','refused','withdrawn')) NOT NULL,
  requested_by uuid NOT NULL,
  requested_at timestamptz DEFAULT now() NOT NULL,
  request_date date NOT NULL,
  new_due_local_date date NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  decided_by uuid,
  decided_at timestamptz,
  decision_reason text CHECK (decision_reason IS NULL OR char_length(btrim(decision_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT pk_work_order_clock_extension PRIMARY KEY (org_id, id);
-- requested: no decision; approved / refused: the decider, the time and a reason; withdrawn (by the requester): the time only
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT ck_work_order_clock_extension_decision CHECK (
  (status IN ('approved','refused')) = (decided_by IS NOT NULL)
  AND (status = 'requested') = (decided_at IS NULL)
  AND (status NOT IN ('approved','refused') OR decision_reason IS NOT NULL)
  AND (status <> 'requested' OR decision_reason IS NULL));
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT ck_work_order_clock_extension_not_requester CHECK (decided_by IS NULL OR decided_by <> requested_by);
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_clock_id FOREIGN KEY (org_id, work_order_id, clock_id) REFERENCES app.work_order_clock (org_id, work_order_id, id);
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_requested_by FOREIGN KEY (org_id, requested_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
-- one open request per clock
CREATE UNIQUE INDEX ux_work_order_clock_extension_open ON app.work_order_clock_extension (org_id, clock_id) WHERE status = 'requested';
CREATE INDEX ix_work_order_clock_extension_clock_id ON app.work_order_clock_extension (org_id, work_order_id, clock_id);
CREATE INDEX ix_work_order_clock_extension_clock ON app.work_order_clock_extension (org_id, clock_id, requested_at);
CREATE INDEX ix_work_order_clock_extension_requested_by ON app.work_order_clock_extension (org_id, requested_by);
CREATE INDEX ix_work_order_clock_extension_decided_by ON app.work_order_clock_extension (org_id, decided_by) WHERE decided_by IS NOT NULL;
ALTER TABLE app.work_order_clock_extension ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_clock_extension FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_clock_extension AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_clock_extension FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_clock_extension TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_clock_extension FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_clock_extension FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_clock_extension FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock_extension FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('clock_id', 'work_order_id');

-- 6.3: the only change is the decision, requested -> approved, refused or withdrawn, once (WW001); nothing but the decision
-- columns changes (WW003)
CREATE FUNCTION app.tg_work_order_clock_extension_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE decide_cols text[] := ARRAY['status','decided_by','decided_at','decision_reason','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status <> 'requested' THEN
    RAISE EXCEPTION 'clock extension % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001';
  END IF;
  IF NEW.status NOT IN ('approved','refused','withdrawn') THEN
    RAISE EXCEPTION 'clock extension % can only be approved, refused or withdrawn', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - decide_cols) IS DISTINCT FROM (to_jsonb(OLD) - decide_cols) THEN
    RAISE EXCEPTION 'clock extension %: only the decision may be written', OLD.id USING ERRCODE = 'WW003';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_clock_extension_frozen BEFORE UPDATE ON app.work_order_clock_extension
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_extension_frozen();
-- no new request on a Closed or imported order (the shared seal, M045); fires first (name order)
CREATE TRIGGER tg_a_work_order_child_sealed BEFORE INSERT ON app.work_order_clock_extension
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 9. work_order_clock_correction
CREATE TABLE app.work_order_clock_correction (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  clock_id uuid NOT NULL,
  work_order_id uuid NOT NULL,
  old_started_at timestamptz NOT NULL,
  old_start_local_date date NOT NULL,
  old_due_local_date date NOT NULL,
  new_started_at timestamptz NOT NULL,
  new_start_local_date date NOT NULL,
  new_due_local_date date NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  explanation jsonb NOT NULL,
  corrected_by uuid NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT pk_work_order_clock_correction PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT fk_work_order_clock_correction_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT fk_work_order_clock_correction_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT fk_work_order_clock_correction_clock_id FOREIGN KEY (org_id, work_order_id, clock_id) REFERENCES app.work_order_clock (org_id, work_order_id, id);
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT fk_work_order_clock_correction_corrected_by FOREIGN KEY (org_id, corrected_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_clock_correction_clock_id ON app.work_order_clock_correction (org_id, work_order_id, clock_id);
CREATE INDEX ix_work_order_clock_correction_clock ON app.work_order_clock_correction (org_id, clock_id, recorded_at);
CREATE INDEX ix_work_order_clock_correction_corrected_by ON app.work_order_clock_correction (org_id, corrected_by);
ALTER TABLE app.work_order_clock_correction ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_clock_correction FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_clock_correction AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_clock_correction FROM PUBLIC;
GRANT SELECT, INSERT ON app.work_order_clock_correction TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_clock_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_clock_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_clock_correction FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_clock_correction FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('clock_id', 'work_order_id');

-- DC10: a correction is append-only; no UPDATE by any role (WW001). Fires first (name order).
CREATE FUNCTION app.tg_work_order_clock_correction_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'clock correction % is append-only (record another correction)', OLD.id USING ERRCODE = 'WW001';
END $$;
CREATE TRIGGER tg_a_work_order_clock_correction_frozen BEFORE UPDATE ON app.work_order_clock_correction
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_correction_frozen();
-- no correction on a Closed or imported order (the shared seal, M045)
CREATE TRIGGER tg_a_work_order_child_sealed BEFORE INSERT ON app.work_order_clock_correction
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();
