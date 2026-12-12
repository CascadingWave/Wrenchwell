-- M051 (Run 4 round R5, inspections, pre-use checks and routes: WOM-50, PMS-22 AC5/AC6, PMS-23, PMS-24; Functional Spec
-- Inspections v1 sections 3, 4, 5.1, 6, 11 and 13 (where the spec says "M049" it means this migration); Developer forks
-- K79-K87). Additive only; M001-M050 are not edited (constraints of earlier tables are dropped and re-added under the same
-- name with every earlier value kept; triggers of earlier tables are re-created, their functions are not edited).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate, tg_immutable_keys, the common audit columns, client_time and device_id (DE3/DE4), an index on every
-- foreign key. Nothing is deleted.
-- 1. app.numbering_sequence.applies_to gains 'inspection_instance' (the inspection number "INS-" + 6 digits, like the PM
--    number; the sequence row is seeded by the configuration baseline, not here).
-- 2. app.pm_cycle (additive): source gains 'retest' (K79: the retest cycle created on a failed inspection, cycle key
--    "retest:<instance id>", trigger_kind 'manual'); pm_cycle_source_check re-added under the same name with every earlier
--    value kept. uq_pm_cycle_instance_cycle UNIQUE (org_id, pm_schedule_id, instance_id, id): the key an inspection instance
--    names its cycle by (a cycle of THAT instance of THAT schedule). Pre-use day cycles (K81) need nothing new: trigger_kind
--    calendar, source sweep, key = the local date, no work order, outcome missed for a day without a submission.
-- 3. app.pm_schedule.certificate_required boolean NOT NULL DEFAULT false (K79, IS5: a certificate number and expiry are
--    required on pass). A protected attribute: the protected-attribute list is C# only (PmScheduleSupport); nothing in SQL.
--    tg_a_pm_schedule_state (M047) compares the whole row, so a Retired schedule stays frozen including this column.
-- 4. app.pm_target (K82, spec 6.3): target_type gains 'stop' (a route stop: an asset OR a location, sequence >= 1);
--    stop_location_id uuid (fk_pm_target_stop_location_id -> location_node, same organization) is the location of a location
--    stop. ck_pm_target_reference re-added: asset, asset_class and location rows unchanged (stop_location_id null), a stop has
--    exactly one of asset_id / stop_location_id and nothing else. ck_pm_target_stop: a stop has sequence >= 1;
--    stop_checklist_template_id (M047 column and key) belongs to stops only. sequence and stop_checklist_template_id (M047)
--    stay mutable (reordering); stop_location_id is immutable (tg_immutable_keys re-created). One live location stop per
--    schedule, location and site (ux_pm_target_stop_location_live); asset stops are unique through ux_pm_target_live (M047).
--    That stops belong to a PM of kind route and the route_stop_max rule are the service's checks.
-- 5. app.work_order_asset.skip_reason text NULL, 1 to 500 (K82: route stop skipped with a reason, or auto-skipped at
--    generation). ck_work_order_asset_skip: a skipped line has outcome not_applicable. tg_work_order_asset_skip (WW001): the
--    reason is written once (at INSERT or NULL -> value), only while the order is open (not completed, closed, cancelled or
--    declined), and never changed or cleared afterwards.
-- 6. app.data_quality_item.kind gains 'meter_outlier' (K85b); data_quality_item_kind_check re-added under the same name with
--    every M018 value kept.
-- 7. app.inspection_instance (spec 4.1, 5.1; K79): the tracker item. number unique per organization, immutable. tier periodic
--    or preuse; source generated, entered or preuse_submission; state due, scheduled, performed, passed, failed or sealed.
--    The PM link (schedule, instance, cycle) is null exactly for source entered (ck_inspection_instance_link); the cycle is a
--    cycle of that instance of that schedule (fk_inspection_instance_pm_cycle_id) and carries one instance
--    (ux_inspection_instance_cycle, IS1 "unique per cycle"). Exactly one of asset_id / location_id. site_id and site_tz_id
--    always. Requirement snapshot (requirement_version, requirement_name, authority, requirement_text, citation) immutable
--    (spec E14: in-flight instances keep their version). Result block: performed_local_date / performed_at, performed_by_kind
--    internal or contractor (a contractor needs a company), inspector user or name, qualification reference, result pass or
--    fail, result_recorded_by / result_recorded_at (the recorder, for the correction separation of duties, K79) exactly when a
--    result exists, result_reason (the planner's reason when the order is not completed), note. Certificate number, file
--    (fk to file_object, same organization) and expiry; valid_through_local_date and next_due_local_date (derived by the
--    service). reminder_days int[] copied from rule data at generation (never a literal here; default empty). sealed_at /
--    sealed_by exactly when sealed. finding_level minor or major with fail_finding exactly when failed;
--    follow_up_work_order_id only on a failed instance; retest_of_instance_id names the failed instance this one retests (at
--    most one retest per instance, ux_inspection_instance_retest_of). expired_at only on passed / sealed. Entered instances
--    are inserted sealed; every other instance is inserted due or scheduled.
--    tg_a_inspection_instance_state (WW001; the service answers 409 ins_invalid_transition): due -> scheduled,
--    scheduled -> due, due|scheduled -> performed, performed -> passed | failed, passed -> sealed (spec 5.1). CHOSEN: the
--    result submit may write the final state in ONE statement, so due|scheduled -> passed | failed | sealed and
--    performed -> sealed are accepted too (the CHECKs still demand the performed block, result, seal and finding of the final
--    state). Sealed and failed are final. expired_at is set once (never changed, never cleared).
--    tg_inspection_sealed_freeze (spec 5.1 "Database enforcement", WW001): once sealed or failed only expired_at,
--    next_due_local_date, reminder_days and the row version bookkeeping may change; on a failed instance the follow-up order
--    may also be linked once (follow_up_work_order_id NULL -> value: the order is created in the same unit of work).
-- 8. app.inspection_addendum (spec 4.2; K79): append-only (ww_app SELECT and INSERT; tg_reject_update refuses every UPDATE,
--    WW001). kind certificate_attached (needs file_id), correction (needs after) or note; effective_local_date and reason
--    (1 to 1000) required; before / after jsonb objects; file_id (fk to file_object, same organization); actor_id the user who
--    recorded it; recorded_at server time. The corrector-is-not-the-recorder rule (403 ins_separation_of_duties) is the
--    service's (the spec allows an audited exception).
-- 9. app.inspection_preuse_check (K81, spec 6.2): one submission per pre-use cycle (uq_inspection_preuse_check_cycle; the
--    cycle is a cycle of pm_schedule_id), asset, site, site_tz_id, submitted_by, submitted_at (server, default now()),
--    client_time, device_id, results (jsonb array, at least one line), all_pass, defect_work_order_id (only when not all pass).
--    Regulated: tg_a_inspection_preuse_check_frozen (WW001) refuses every change except the row version bookkeeping and
--    linking the defect order once (defect_work_order_id NULL -> value on a submission that is not all pass).
-- Notification type inspection_defect, record types inspection_instance, inspection_addendum and inspection_preuse_check
-- (regulated, never purged) and rule set scheduling.inspections version 1 are seeded by SystemSeeder (system-seed.json), not
-- here. The checklists.execute permission needs no SQL change: 'execute' is in permission_action_check since M031 (the
-- permission rows come from area_actions).
-- Locks: numbering_sequence, pm_cycle, pm_schedule and pm_target are small (Run 1 / Run 4 configuration tables): catalog
-- changes, CHECKs and one unique index. work_order_asset and data_quality_item grow: the new column is nullable (catalog
-- only), the CHECKs are added NOT VALID and then validated (SHARE UPDATE EXCLUSIVE, the scan does not block writes); flagged:
-- each validation reads the table once. The three new tables are empty.

-- ---------------------------------------------------------------- 1. numbering sequence 'inspection_instance'
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request',
  'pm_schedule',
  'inspection_instance'));

-- ---------------------------------------------------------------- 2. pm_cycle: retest source; the instance-cycle key
ALTER TABLE app.pm_cycle DROP CONSTRAINT pm_cycle_source_check;
ALTER TABLE app.pm_cycle ADD CONSTRAINT pm_cycle_source_check CHECK (source IN ('sweep','manual','catch_up','resume','retest'));
-- the key an inspection instance names its cycle by (a cycle of THAT instance of THAT schedule)
ALTER TABLE app.pm_cycle ADD CONSTRAINT uq_pm_cycle_instance_cycle UNIQUE (org_id, pm_schedule_id, instance_id, id);

-- ---------------------------------------------------------------- 3. pm_schedule.certificate_required
ALTER TABLE app.pm_schedule ADD COLUMN certificate_required boolean DEFAULT false NOT NULL;

-- ---------------------------------------------------------------- 4. pm_target: route stops
ALTER TABLE app.pm_target ADD COLUMN stop_location_id uuid;
ALTER TABLE app.pm_target DROP CONSTRAINT pm_target_target_type_check;
ALTER TABLE app.pm_target ADD CONSTRAINT pm_target_target_type_check CHECK (target_type IN ('asset','asset_class','location','stop'));
-- exactly the reference of the target type; a stop is an asset or a location
ALTER TABLE app.pm_target DROP CONSTRAINT ck_pm_target_reference;
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_reference CHECK (
  (target_type = 'asset' AND asset_id IS NOT NULL AND asset_class_id IS NULL AND location_id IS NULL AND stop_location_id IS NULL)
  OR (target_type = 'asset_class' AND asset_class_id IS NOT NULL AND asset_id IS NULL AND location_id IS NULL AND stop_location_id IS NULL)
  OR (target_type = 'location' AND location_id IS NOT NULL AND asset_id IS NULL AND asset_class_id IS NULL AND stop_location_id IS NULL)
  OR (target_type = 'stop' AND asset_class_id IS NULL AND location_id IS NULL AND num_nonnulls(asset_id, stop_location_id) = 1));
-- a stop is ordered (sequence >= 1); the stop checklist belongs to stops only
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_stop CHECK (
  (target_type <> 'stop' OR sequence >= 1) AND (stop_checklist_template_id IS NULL OR target_type = 'stop'));
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_stop_location_id FOREIGN KEY (org_id, stop_location_id) REFERENCES app.location_node (org_id, id);
CREATE INDEX ix_pm_target_stop_location_id ON app.pm_target (org_id, stop_location_id) WHERE stop_location_id IS NOT NULL;
-- one live location stop per schedule, location and site (asset stops: ux_pm_target_live)
CREATE UNIQUE INDEX ux_pm_target_stop_location_live ON app.pm_target (org_id, pm_schedule_id, stop_location_id, site_id)
  WHERE target_type = 'stop' AND stop_location_id IS NOT NULL AND removed_at IS NULL;
-- the stop location is written at INSERT only (WW003)
DROP TRIGGER tg_immutable_keys ON app.pm_target;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_target FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pm_schedule_id', 'target_type', 'asset_id', 'asset_class_id', 'location_id', 'site_id', 'stop_location_id');

-- ---------------------------------------------------------------- 5. work_order_asset.skip_reason
ALTER TABLE app.work_order_asset ADD COLUMN skip_reason text CHECK (skip_reason IS NULL OR char_length(btrim(skip_reason)) BETWEEN 1 AND 500);
-- a skipped stop is not applicable
ALTER TABLE app.work_order_asset ADD CONSTRAINT ck_work_order_asset_skip CHECK (skip_reason IS NULL OR outcome = 'not_applicable') NOT VALID;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT ck_work_order_asset_skip;

-- K82: the skip reason is written once, while the order is open; never changed or cleared (WW001)
CREATE FUNCTION app.tg_work_order_asset_skip() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE parent_status text;
BEGIN
  IF TG_OP = 'UPDATE' AND OLD.skip_reason IS NOT NULL AND NEW.skip_reason IS DISTINCT FROM OLD.skip_reason THEN
    RAISE EXCEPTION 'work order line %: the skip reason is recorded once and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF NEW.skip_reason IS NOT NULL AND (TG_OP = 'INSERT' OR OLD.skip_reason IS NULL) THEN
    SELECT w.status INTO parent_status FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.work_order_id;
    IF parent_status IN ('completed','closed','cancelled','declined') THEN
      RAISE EXCEPTION 'work order %: a stop is skipped only while the order is open (it is %)', NEW.work_order_id, parent_status USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_asset_skip BEFORE INSERT OR UPDATE ON app.work_order_asset
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_asset_skip();

-- ---------------------------------------------------------------- 6. data quality kind 'meter_outlier'
ALTER TABLE app.data_quality_item DROP CONSTRAINT data_quality_item_kind_check;
ALTER TABLE app.data_quality_item ADD CONSTRAINT data_quality_item_kind_check CHECK (kind IN (
  'duplicate_serial','similar_name','catch_all_asset','tag_reuse','missing_field','import_warning','meter_decrease',
  'naming_convention','date_order',
  'meter_outlier')) NOT VALID;
ALTER TABLE app.data_quality_item VALIDATE CONSTRAINT data_quality_item_kind_check;

-- ---------------------------------------------------------------- 7. inspection_instance
CREATE TABLE app.inspection_instance (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 3 AND 20) NOT NULL,
  tier text CHECK (tier IN ('periodic','preuse')) NOT NULL,
  source text CHECK (source IN ('generated','entered','preuse_submission')) NOT NULL,
  state text DEFAULT 'due' CHECK (state IN ('due','scheduled','performed','passed','failed','sealed')) NOT NULL,
  pm_schedule_id uuid,
  pm_instance_id uuid,
  pm_cycle_id uuid,
  asset_id uuid,
  location_id uuid,
  site_id uuid NOT NULL,
  work_order_id uuid,
  requirement_version integer CHECK (requirement_version IS NULL OR requirement_version >= 1),
  requirement_name text CHECK (requirement_name IS NULL OR char_length(btrim(requirement_name)) BETWEEN 1 AND 200),
  authority text CHECK (authority IS NULL OR char_length(authority) <= 500),
  requirement_text text CHECK (requirement_text IS NULL OR char_length(requirement_text) <= 4000),
  citation text CHECK (citation IS NULL OR char_length(btrim(citation)) BETWEEN 1 AND 500),
  due_local_date date,
  hard_max_local_date date,
  scheduled_start timestamptz,
  scheduled_end timestamptz,
  schedule_reason text CHECK (schedule_reason IS NULL OR char_length(btrim(schedule_reason)) BETWEEN 1 AND 1000),
  performed_local_date date,
  performed_at timestamptz,
  performed_by_kind text CHECK (performed_by_kind IS NULL OR performed_by_kind IN ('internal','contractor')),
  inspector_user_id uuid,
  inspector_name text CHECK (inspector_name IS NULL OR char_length(btrim(inspector_name)) BETWEEN 1 AND 200),
  inspector_company text CHECK (inspector_company IS NULL OR char_length(btrim(inspector_company)) BETWEEN 1 AND 200),
  inspector_qualification_ref text CHECK (inspector_qualification_ref IS NULL OR char_length(btrim(inspector_qualification_ref)) BETWEEN 1 AND 200),
  result text CHECK (result IS NULL OR result IN ('pass','fail')),
  result_recorded_by uuid,
  result_recorded_at timestamptz,
  result_reason text CHECK (result_reason IS NULL OR char_length(btrim(result_reason)) BETWEEN 1 AND 1000),
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 2000),
  certificate_number text CHECK (certificate_number IS NULL OR char_length(btrim(certificate_number)) BETWEEN 1 AND 100),
  certificate_file_id uuid,
  certificate_expiry_local_date date,
  valid_through_local_date date,
  next_due_local_date date,
  reminder_days integer[] DEFAULT '{}' CHECK (array_position(reminder_days, NULL) IS NULL AND 0 <= ALL (reminder_days)) NOT NULL,
  sealed_at timestamptz,
  sealed_by uuid,
  finding_level text CHECK (finding_level IS NULL OR finding_level IN ('minor','major')),
  fail_finding text CHECK (fail_finding IS NULL OR char_length(btrim(fail_finding)) BETWEEN 1 AND 2000),
  follow_up_work_order_id uuid,
  out_of_service_requested boolean DEFAULT false NOT NULL,
  retest_of_instance_id uuid,
  expired_at timestamptz,
  site_tz_id text CHECK (char_length(site_tz_id) BETWEEN 1 AND 64) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.inspection_instance ADD CONSTRAINT pk_inspection_instance PRIMARY KEY (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT uq_inspection_instance_number UNIQUE (org_id, number);
-- the PM link is null exactly for an instance entered from an existing certificate (spec 4.1, 4.3)
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_link CHECK (
  (source = 'entered') = (pm_schedule_id IS NULL) AND (pm_schedule_id IS NULL) = (pm_instance_id IS NULL) AND (pm_schedule_id IS NULL) = (pm_cycle_id IS NULL));
-- an existing certificate is entered sealed; a generated item has its due date
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_entered CHECK (source <> 'entered' OR state = 'sealed');
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_due CHECK (source = 'entered' OR due_local_date IS NOT NULL);
-- an asset, or a location for building-level items
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_target CHECK (num_nonnulls(asset_id, location_id) = 1);
-- Scheduled has its start; an end needs a start and does not precede it
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_scheduled CHECK (
  (state <> 'scheduled' OR scheduled_start IS NOT NULL) AND (scheduled_end IS NULL OR (scheduled_start IS NOT NULL AND scheduled_end >= scheduled_start)));
-- performed from Performed on; a contractor names the company; a generated result names the inspector (user or name)
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_performed CHECK (
  (state IN ('due','scheduled')) = (performed_local_date IS NULL)
  AND (performed_by_kind IS DISTINCT FROM 'contractor' OR inspector_company IS NOT NULL)
  AND (source = 'entered' OR performed_local_date IS NULL OR inspector_user_id IS NOT NULL OR inspector_name IS NOT NULL));
-- the result of the state: none before it is known, pass for Passed / Sealed, fail for Failed; recorded by whom and when
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_result CHECK (
  (result IS NULL) = (state IN ('due','scheduled','performed'))
  AND (state NOT IN ('passed','sealed') OR result = 'pass')
  AND (state <> 'failed' OR result = 'fail')
  AND (result IS NULL) = (result_recorded_by IS NULL) AND (result_recorded_by IS NULL) = (result_recorded_at IS NULL));
-- sealed exactly when the seal is recorded (who and when)
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_sealed CHECK (
  (state = 'sealed') = (sealed_at IS NOT NULL) AND (sealed_at IS NULL) = (sealed_by IS NULL));
-- IS7: a failed instance carries its finding level and note (and only a failed one); the follow-up order belongs to it
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_failed CHECK (
  (state = 'failed') = (finding_level IS NOT NULL) AND (finding_level IS NULL) = (fail_finding IS NULL)
  AND (follow_up_work_order_id IS NULL OR state = 'failed'));
-- IS9: only a passed or sealed certificate expires (a flag, the record stays sealed)
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_expired CHECK (expired_at IS NULL OR state IN ('passed','sealed'));
ALTER TABLE app.inspection_instance ADD CONSTRAINT ck_inspection_instance_retest CHECK (retest_of_instance_id IS DISTINCT FROM id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
-- an instance of THAT schedule; a cycle of THAT instance of THAT schedule
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_pm_instance_id FOREIGN KEY (org_id, pm_schedule_id, pm_instance_id) REFERENCES app.pm_instance (org_id, pm_schedule_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_pm_cycle_id FOREIGN KEY (org_id, pm_schedule_id, pm_instance_id, pm_cycle_id) REFERENCES app.pm_cycle (org_id, pm_schedule_id, instance_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_location_id FOREIGN KEY (org_id, location_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_inspector_user_id FOREIGN KEY (org_id, inspector_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_result_recorded_by FOREIGN KEY (org_id, result_recorded_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_certificate_file_id FOREIGN KEY (org_id, certificate_file_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_sealed_by FOREIGN KEY (org_id, sealed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_follow_up_work_order_id FOREIGN KEY (org_id, follow_up_work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.inspection_instance ADD CONSTRAINT fk_inspection_instance_retest_of_instance_id FOREIGN KEY (org_id, retest_of_instance_id) REFERENCES app.inspection_instance (org_id, id);
-- IS1: one instance per generated cycle (the cycle is per instance, the instance per asset)
CREATE UNIQUE INDEX ux_inspection_instance_cycle ON app.inspection_instance (org_id, pm_cycle_id) WHERE pm_cycle_id IS NOT NULL;
-- IS7 / E16: at most one retest per failed instance (idempotent retest)
CREATE UNIQUE INDEX ux_inspection_instance_retest_of ON app.inspection_instance (org_id, retest_of_instance_id) WHERE retest_of_instance_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_pm_schedule_id ON app.inspection_instance (org_id, pm_schedule_id) WHERE pm_schedule_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_pm_instance_id ON app.inspection_instance (org_id, pm_schedule_id, pm_instance_id) WHERE pm_instance_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_pm_cycle_id ON app.inspection_instance (org_id, pm_schedule_id, pm_instance_id, pm_cycle_id) WHERE pm_cycle_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_asset_id ON app.inspection_instance (org_id, asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_location_id ON app.inspection_instance (org_id, location_id) WHERE location_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_site_id ON app.inspection_instance (org_id, site_id);
CREATE INDEX ix_inspection_instance_work_order_id ON app.inspection_instance (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_inspector_user_id ON app.inspection_instance (org_id, inspector_user_id) WHERE inspector_user_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_result_recorded_by ON app.inspection_instance (org_id, result_recorded_by) WHERE result_recorded_by IS NOT NULL;
CREATE INDEX ix_inspection_instance_certificate_file_id ON app.inspection_instance (org_id, certificate_file_id) WHERE certificate_file_id IS NOT NULL;
CREATE INDEX ix_inspection_instance_sealed_by ON app.inspection_instance (org_id, sealed_by) WHERE sealed_by IS NOT NULL;
CREATE INDEX ix_inspection_instance_follow_up_work_order_id ON app.inspection_instance (org_id, follow_up_work_order_id) WHERE follow_up_work_order_id IS NOT NULL;
-- tracker list: by state and due date; tiles "due in 30/60/90" per site (open items only)
CREATE INDEX ix_inspection_instance_state ON app.inspection_instance (org_id, state, due_local_date);
CREATE INDEX ix_inspection_instance_open_due ON app.inspection_instance (org_id, site_id, due_local_date) WHERE state IN ('due','scheduled','performed');
-- tiles "expiring in 30/60/90" per site and the daily expiry sweep (IS9: not yet flagged)
CREATE INDEX ix_inspection_instance_expiry ON app.inspection_instance (org_id, site_id, certificate_expiry_local_date)
  WHERE state IN ('passed','sealed') AND certificate_expiry_local_date IS NOT NULL;
CREATE INDEX ix_inspection_instance_expiry_sweep ON app.inspection_instance (org_id, certificate_expiry_local_date)
  WHERE state IN ('passed','sealed') AND certificate_expiry_local_date IS NOT NULL AND expired_at IS NULL;
ALTER TABLE app.inspection_instance ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.inspection_instance FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.inspection_instance AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.inspection_instance FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.inspection_instance TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.inspection_instance FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.inspection_instance FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.inspection_instance FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.inspection_instance FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'tier', 'source', 'pm_schedule_id', 'pm_instance_id', 'pm_cycle_id', 'asset_id', 'location_id', 'site_id',
  'requirement_version', 'requirement_name', 'authority', 'requirement_text', 'citation', 'retest_of_instance_id', 'created_at', 'created_by');

-- spec 5.1 (WW001; the service answers 409 ins_invalid_transition). Fires first (name order).
CREATE FUNCTION app.tg_inspection_instance_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    -- IS1 / retest: a generated item starts Due (or Scheduled when its order already is); 4.3: an entered one is Sealed (CHECK)
    IF NEW.source <> 'entered' AND NEW.state NOT IN ('due','scheduled') THEN
      RAISE EXCEPTION 'inspection %: a new instance starts Due, not %', NEW.number, NEW.state USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  -- IS9: the expired flag is set once; never changed, never cleared
  IF OLD.expired_at IS NOT NULL AND NEW.expired_at IS DISTINCT FROM OLD.expired_at THEN
    RAISE EXCEPTION 'inspection %: the expiry is recorded once and cannot change', OLD.number USING ERRCODE = 'WW001';
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN (
       'due>scheduled','scheduled>due','due>performed','scheduled>performed','performed>passed','performed>failed','passed>sealed',
       -- the result submit writes the final state in one statement (IS4 + IS5 + IS6, or IS4 + IS7)
       'due>passed','due>failed','due>sealed','scheduled>passed','scheduled>failed','scheduled>sealed','performed>sealed') THEN
    RAISE EXCEPTION 'inspection %: % to % is not a permitted transition', OLD.number, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_inspection_instance_state BEFORE INSERT OR UPDATE ON app.inspection_instance
  FOR EACH ROW EXECUTE FUNCTION app.tg_inspection_instance_state();

-- spec 5.1 "Database enforcement": once Sealed or Failed the content is frozen; only the expired flag, the next due, the
-- reminder bookkeeping and the row version bookkeeping may change; a failed instance may link its follow-up order once (WW001).
CREATE FUNCTION app.tg_inspection_sealed_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['expired_at','next_due_local_date','reminder_days','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state NOT IN ('sealed','failed') THEN
    RETURN NEW;
  END IF;
  IF OLD.state = 'failed' AND OLD.follow_up_work_order_id IS NULL THEN
    keep_cols := keep_cols || 'follow_up_work_order_id'::text;
  END IF;
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'inspection % is % and its content cannot change (record an addendum)', OLD.number, OLD.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_inspection_sealed_freeze BEFORE UPDATE ON app.inspection_instance
  FOR EACH ROW EXECUTE FUNCTION app.tg_inspection_sealed_freeze();

-- ---------------------------------------------------------------- 8. inspection_addendum (append-only)
CREATE TABLE app.inspection_addendum (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  instance_id uuid NOT NULL,
  kind text CHECK (kind IN ('certificate_attached','correction','note')) NOT NULL,
  effective_local_date date NOT NULL,
  before jsonb CHECK (before IS NULL OR jsonb_typeof(before) = 'object'),
  after jsonb CHECK (after IS NULL OR jsonb_typeof(after) = 'object'),
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  file_id uuid,
  actor_id uuid NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.inspection_addendum ADD CONSTRAINT pk_inspection_addendum PRIMARY KEY (org_id, id);
-- a certificate addendum carries its file; a correction carries the corrected values
ALTER TABLE app.inspection_addendum ADD CONSTRAINT ck_inspection_addendum_kind CHECK (
  (kind <> 'certificate_attached' OR file_id IS NOT NULL) AND (kind <> 'correction' OR after IS NOT NULL));
ALTER TABLE app.inspection_addendum ADD CONSTRAINT fk_inspection_addendum_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.inspection_addendum ADD CONSTRAINT fk_inspection_addendum_instance_id FOREIGN KEY (org_id, instance_id) REFERENCES app.inspection_instance (org_id, id);
ALTER TABLE app.inspection_addendum ADD CONSTRAINT fk_inspection_addendum_file_id FOREIGN KEY (org_id, file_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.inspection_addendum ADD CONSTRAINT fk_inspection_addendum_actor_id FOREIGN KEY (org_id, actor_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_inspection_addendum_instance_id ON app.inspection_addendum (org_id, instance_id, recorded_at);
CREATE INDEX ix_inspection_addendum_file_id ON app.inspection_addendum (org_id, file_id) WHERE file_id IS NOT NULL;
CREATE INDEX ix_inspection_addendum_actor_id ON app.inspection_addendum (org_id, actor_id);
ALTER TABLE app.inspection_addendum ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.inspection_addendum FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.inspection_addendum AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.inspection_addendum FROM PUBLIC;
GRANT SELECT, INSERT ON app.inspection_addendum TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.inspection_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.inspection_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.inspection_addendum FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.inspection_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('instance_id', 'created_at', 'created_by');
-- spec 4.2: append-only for every role (WW001)
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.inspection_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- ---------------------------------------------------------------- 9. inspection_preuse_check (regulated, frozen on insert)
CREATE TABLE app.inspection_preuse_check (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  pm_cycle_id uuid NOT NULL,
  asset_id uuid NOT NULL,
  site_id uuid NOT NULL,
  site_tz_id text CHECK (char_length(site_tz_id) BETWEEN 1 AND 64) NOT NULL,
  submitted_by uuid NOT NULL,
  submitted_at timestamptz DEFAULT now() NOT NULL,
  results jsonb CHECK (jsonb_typeof(results) = 'array' AND jsonb_array_length(results) >= 1) NOT NULL,
  all_pass boolean NOT NULL,
  defect_work_order_id uuid,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT pk_inspection_preuse_check PRIMARY KEY (org_id, id);
-- one submission per pre-use day cycle (double tap returns the same submission)
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT uq_inspection_preuse_check_cycle UNIQUE (org_id, pm_cycle_id);
-- an all-pass check creates no order
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT ck_inspection_preuse_check_defect CHECK (NOT all_pass OR defect_work_order_id IS NULL);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
-- a cycle of THAT schedule
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_pm_cycle_id FOREIGN KEY (org_id, pm_schedule_id, pm_cycle_id) REFERENCES app.pm_cycle (org_id, pm_schedule_id, id);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_submitted_by FOREIGN KEY (org_id, submitted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT fk_inspection_preuse_check_defect_work_order_id FOREIGN KEY (org_id, defect_work_order_id) REFERENCES app.work_order (org_id, id);
CREATE INDEX ix_inspection_preuse_check_pm_cycle_id ON app.inspection_preuse_check (org_id, pm_schedule_id, pm_cycle_id);
CREATE INDEX ix_inspection_preuse_check_asset_id ON app.inspection_preuse_check (org_id, asset_id, submitted_at DESC);
-- the Pre-use checks tab: recent submissions per site
CREATE INDEX ix_inspection_preuse_check_site_id ON app.inspection_preuse_check (org_id, site_id, submitted_at DESC);
CREATE INDEX ix_inspection_preuse_check_submitted_by ON app.inspection_preuse_check (org_id, submitted_by);
CREATE INDEX ix_inspection_preuse_check_defect_work_order_id ON app.inspection_preuse_check (org_id, defect_work_order_id) WHERE defect_work_order_id IS NOT NULL;
ALTER TABLE app.inspection_preuse_check ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.inspection_preuse_check FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.inspection_preuse_check AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.inspection_preuse_check FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.inspection_preuse_check TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.inspection_preuse_check FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.inspection_preuse_check FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.inspection_preuse_check FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.inspection_preuse_check FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pm_schedule_id', 'pm_cycle_id', 'asset_id', 'site_id', 'submitted_by', 'submitted_at', 'created_at', 'created_by');

-- K81: a submission is frozen on insert (regulated); the only change is linking the defect order once on a submission that
-- is not all pass, and the row version bookkeeping (WW001). Fires first (name order).
CREATE FUNCTION app.tg_inspection_preuse_check_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.defect_work_order_id IS NULL AND NOT OLD.all_pass THEN
    keep_cols := keep_cols || 'defect_work_order_id'::text;
  END IF;
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'pre-use check % is a submitted regulated record and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_inspection_preuse_check_frozen BEFORE UPDATE ON app.inspection_preuse_check
  FOR EACH ROW EXECUTE FUNCTION app.tg_inspection_preuse_check_frozen();
