-- M065 (Run 5 round R4, calibration records: INV-30; Functional Spec Inventory v1 section 12; Run 5 Architecture Addendum D20;
-- R4 build contract sections 0 (K227 to K229) and 1). Additive only; M001-M064 are not edited. Nothing is deleted and no
-- existing value is rewritten. A calibration record is a regulated record: once approved it is sealed by the database.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate, the common
-- audit columns, row_version with tg_bump_row_version, tg_immutable_keys, an index on every foreign key. Measured values are
-- exact decimals numeric(18,6).
-- 1. app.numbering_sequence.applies_to gains calibration_record (K227, "CAL-" + 6 digits; the M059 list re-added under the
--    same name, NOT VALID then validated). The sequence row of every organization comes from baseline-config.json through
--    ConfigBaseline.EnsureAsync (provisioning and the release upgrade), not from SQL.
-- 2. app.calibration_record (D20): number unique per organization; the asset (the instrument flag is the service's, 422
--    not_an_instrument); performed_on; the performer (a user) or the provider, at least one (ck_calibration_record_performer);
--    standard used 1 to 300 and its certificate reference; the certificate file (attached_to_type calibration_record; no value
--    CHECK on file_object.attached_to_type, M003); result pass | fail | adjusted (server computed); next_due after
--    performed_on, required on an approved pass or adjusted record (ck_calibration_record_next_due); state draft | approved,
--    approved exactly with who and when (ck_calibration_record_approved), the approver never the performer nor the recorder
--    (created_by) (ck_calibration_record_approver, 409 approver_is_performer); corrects_record_id (a correction is a new
--    record; never itself); follow_up_work_order_id only on an approved record that was not a pass
--    (ck_calibration_record_follow_up), one record per follow-up order (ux_calibration_record_follow_up).
--    tg_calibration_record_sealed (the tg_custody_returned_freeze recipe, WW001 calibration_sealed): an approved record never
--    changes, except that follow_up_work_order_id may be set once from null (the corrective order made in the approving
--    transaction). tg_a_calibration_record_rules (WW001, labelled): inserted as a draft (ck_calibration_record_transition);
--    at approval the record has at least one live point (ck_calibration_record_points) and its result equals the result of
--    its live points (ck_calibration_record_result: pass when every point was found in tolerance; adjusted when some were
--    found out and every one of those was left in tolerance; fail otherwise). Number, asset and corrects_record_id
--    immutable (WW003).
-- 3. app.calibration_point: point_no unique among live points of a record; nominal value, unit 1 to 20, as-found and as-left
--    values, tolerance plus and minus >= 0; found_in_tolerance / left_in_tolerance are written by the service and checked
--    here against the values (ck_calibration_point_found, ck_calibration_point_left: in tolerance means nominal - minus <=
--    value <= nominal + plus); removed (soft, a draft edit) with who and when. tg_a_calibration_point_rules (WW001,
--    calibration_sealed): a point is added or changed only while its record is a draft. record_id immutable.
-- Locks: numbering_sequence (small) is scanned once to validate; the other objects are new, empty tables.

-- ---------------------------------------------------------------- 1. numbering kind calibration_record (K227)
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request',
  'pm_schedule',
  'inspection_instance',
  'automation_rule',
  'project',
  'requisition','purchase_order','receipt','count_sheet','transfer','part_code','bin_code',
  'calibration_record')) NOT VALID;
ALTER TABLE app.numbering_sequence VALIDATE CONSTRAINT numbering_sequence_applies_to_check;

-- ---------------------------------------------------------------- 2. calibration_record (D20)
CREATE TABLE app.calibration_record (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  asset_id uuid NOT NULL,
  performed_on date NOT NULL,
  performed_by_user_id uuid,
  provider text CHECK (provider IS NULL OR char_length(btrim(provider)) BETWEEN 1 AND 200),
  standard_used text CHECK (char_length(btrim(standard_used)) BETWEEN 1 AND 300) NOT NULL,
  standard_certificate_ref text CHECK (standard_certificate_ref IS NULL OR char_length(btrim(standard_certificate_ref)) BETWEEN 1 AND 120),
  certificate_file_id uuid,
  result text CHECK (result IN ('pass','fail','adjusted')) NOT NULL,
  next_due date,
  state text DEFAULT 'draft' CHECK (state IN ('draft','approved')) NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  corrects_record_id uuid,
  follow_up_work_order_id uuid,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.calibration_record ADD CONSTRAINT pk_calibration_record PRIMARY KEY (org_id, id);
ALTER TABLE app.calibration_record ADD CONSTRAINT uq_calibration_record_number UNIQUE (org_id, number);
-- performed by a person or a provider (or both)
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_performer CHECK (performed_by_user_id IS NOT NULL OR provider IS NOT NULL);
-- the next due date is after the calibration; an approved pass or adjusted record has one (422 next_due_required)
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_next_due CHECK (
  (next_due IS NULL OR next_due > performed_on)
  AND (state = 'draft' OR result = 'fail' OR next_due IS NOT NULL));
-- approved exactly with who and when
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_approved CHECK (
  (state = 'approved') = (approved_at IS NOT NULL) AND (approved_at IS NULL) = (approved_by IS NULL));
-- the approver is neither the performer nor the person who recorded it (409 approver_is_performer)
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_approver CHECK (
  approved_by IS NULL OR (approved_by <> created_by AND approved_by IS DISTINCT FROM performed_by_user_id));
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_corrects_self CHECK (corrects_record_id IS NULL OR corrects_record_id <> id);
-- the corrective order belongs to an approved record that was found out of tolerance
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_follow_up CHECK (
  follow_up_work_order_id IS NULL OR (state = 'approved' AND result <> 'pass'));
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_performed_by_user_id FOREIGN KEY (org_id, performed_by_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_certificate_file_id FOREIGN KEY (org_id, certificate_file_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_corrects_record_id FOREIGN KEY (org_id, corrects_record_id) REFERENCES app.calibration_record (org_id, id);
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_follow_up_work_order_id FOREIGN KEY (org_id, follow_up_work_order_id) REFERENCES app.work_order (org_id, id);
-- one record per corrective order (the replay answers the stored order)
CREATE UNIQUE INDEX ux_calibration_record_follow_up ON app.calibration_record (org_id, follow_up_work_order_id) WHERE follow_up_work_order_id IS NOT NULL;
-- the instrument's history and its latest approved record (calibration status, impact list)
CREATE INDEX ix_calibration_record_asset_id ON app.calibration_record (org_id, asset_id, performed_on DESC);
CREATE INDEX ix_calibration_record_approved ON app.calibration_record (org_id, asset_id, approved_at DESC) WHERE state = 'approved';
-- the due reminders and the list sorted by next due
CREATE INDEX ix_calibration_record_next_due ON app.calibration_record (org_id, next_due) WHERE state = 'approved' AND next_due IS NOT NULL;
CREATE INDEX ix_calibration_record_state ON app.calibration_record (org_id, state, created_at DESC);
CREATE INDEX ix_calibration_record_performed_by_user_id ON app.calibration_record (org_id, performed_by_user_id) WHERE performed_by_user_id IS NOT NULL;
CREATE INDEX ix_calibration_record_certificate_file_id ON app.calibration_record (org_id, certificate_file_id) WHERE certificate_file_id IS NOT NULL;
CREATE INDEX ix_calibration_record_approved_by ON app.calibration_record (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_calibration_record_corrects_record_id ON app.calibration_record (org_id, corrects_record_id) WHERE corrects_record_id IS NOT NULL;
ALTER TABLE app.calibration_record ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.calibration_record FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.calibration_record AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.calibration_record FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.calibration_record TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.calibration_record FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.calibration_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.calibration_record FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.calibration_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'asset_id', 'corrects_record_id', 'created_at', 'created_by');

-- an approved calibration record is sealed (the tg_custody_returned_freeze recipe): it never changes, except that the
-- corrective order of the approving transaction may be recorded once. A correction is a new record naming
-- corrects_record_id (WW001, calibration_sealed). Fires first (name order: tg_a_ before tg_b_).
CREATE FUNCTION app.tg_calibration_record_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','follow_up_work_order_id'];
BEGIN
  IF OLD.state = 'approved' AND (
       (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)
       OR (OLD.follow_up_work_order_id IS NOT NULL AND NEW.follow_up_work_order_id IS DISTINCT FROM OLD.follow_up_work_order_id)) THEN
    RAISE EXCEPTION 'calibration record % is approved and sealed; record a correction instead', OLD.number
      USING ERRCODE = 'WW001', CONSTRAINT = 'calibration_sealed';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_calibration_record_sealed BEFORE UPDATE ON app.calibration_record
  FOR EACH ROW EXECUTE FUNCTION app.tg_calibration_record_sealed();

-- saved as a draft; at approval the result equals the result of the live points (WW001, labelled; the service computes the
-- result and checks first).
CREATE FUNCTION app.tg_calibration_record_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  n_points integer;
  n_found_out integer;
  n_out_not_left_in integer;
  computed text;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state <> 'draft' THEN
      RAISE EXCEPTION 'calibration record %: a new record is saved as a draft', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_calibration_record_transition';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.state = 'draft' AND NEW.state = 'approved' THEN
    SELECT count(*), count(*) FILTER (WHERE NOT p.found_in_tolerance),
           count(*) FILTER (WHERE NOT p.found_in_tolerance AND p.left_in_tolerance IS NOT TRUE)
      INTO n_points, n_found_out, n_out_not_left_in
      FROM app.calibration_point p
      WHERE p.org_id = NEW.org_id AND p.record_id = NEW.id AND p.removed_at IS NULL;
    IF n_points = 0 THEN
      RAISE EXCEPTION 'calibration record %: at least one point is required', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_calibration_record_points';
    END IF;
    computed := CASE WHEN n_found_out = 0 THEN 'pass' WHEN n_out_not_left_in = 0 THEN 'adjusted' ELSE 'fail' END;
    IF NEW.result <> computed THEN
      RAISE EXCEPTION 'calibration record %: the result % does not match its points (%)', NEW.number, NEW.result, computed
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_calibration_record_result';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_b_calibration_record_rules BEFORE INSERT OR UPDATE ON app.calibration_record
  FOR EACH ROW EXECUTE FUNCTION app.tg_calibration_record_rules();

-- ---------------------------------------------------------------- 3. calibration_point
CREATE TABLE app.calibration_point (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_id uuid NOT NULL,
  point_no integer CHECK (point_no >= 1) NOT NULL,
  nominal_value numeric(18,6) NOT NULL,
  unit text CHECK (char_length(btrim(unit)) BETWEEN 1 AND 20) NOT NULL,
  as_found_value numeric(18,6) NOT NULL,
  as_left_value numeric(18,6),
  tolerance_plus numeric(18,6) CHECK (tolerance_plus >= 0) NOT NULL,
  tolerance_minus numeric(18,6) CHECK (tolerance_minus >= 0) NOT NULL,
  found_in_tolerance boolean NOT NULL,
  left_in_tolerance boolean,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.calibration_point ADD CONSTRAINT pk_calibration_point PRIMARY KEY (org_id, id);
-- the in-tolerance flags agree with the values (a figure is never computed differently from its definition)
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_found CHECK (
  found_in_tolerance = (as_found_value BETWEEN nominal_value - tolerance_minus AND nominal_value + tolerance_plus));
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_left CHECK (
  (as_left_value IS NULL) = (left_in_tolerance IS NULL)
  AND (as_left_value IS NULL OR left_in_tolerance = (as_left_value BETWEEN nominal_value - tolerance_minus AND nominal_value + tolerance_plus)));
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.calibration_point ADD CONSTRAINT fk_calibration_point_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.calibration_point ADD CONSTRAINT fk_calibration_point_record_id FOREIGN KEY (org_id, record_id) REFERENCES app.calibration_record (org_id, id);
ALTER TABLE app.calibration_point ADD CONSTRAINT fk_calibration_point_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_calibration_point_no ON app.calibration_point (org_id, record_id, point_no) WHERE removed_at IS NULL;
CREATE INDEX ix_calibration_point_record_id ON app.calibration_point (org_id, record_id);
CREATE INDEX ix_calibration_point_removed_by ON app.calibration_point (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.calibration_point ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.calibration_point FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.calibration_point AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.calibration_point FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.calibration_point TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.calibration_point FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.calibration_point FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.calibration_point FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.calibration_point FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'record_id', 'created_at', 'created_by');

-- the points of an approved record are sealed with it (WW001, calibration_sealed). The record row is read FOR SHARE so an
-- approval committing at the same moment is serialized with the point write. Fires first (name order).
CREATE FUNCTION app.tg_calibration_point_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE r_state text;
BEGIN
  SELECT r.state INTO r_state FROM app.calibration_record r WHERE r.org_id = NEW.org_id AND r.id = NEW.record_id FOR SHARE;
  -- a missing record is the key's error (23503)
  IF FOUND AND r_state <> 'draft' THEN
    RAISE EXCEPTION 'calibration point %: the record is approved and sealed', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'calibration_sealed';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_calibration_point_rules BEFORE INSERT OR UPDATE ON app.calibration_point
  FOR EACH ROW EXECUTE FUNCTION app.tg_calibration_point_rules();
