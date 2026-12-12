-- M090 (Run 9 round R2, part B: PEN-15 source floor with acknowledgment, PEN-16 retention anchors evaluated; Functional Spec Pack enablement
-- R2 sections 2.2, 3.3, 8; Addendum D20; forks K512, K513). Additive only: M001-M089 are not edited.
-- 1. rules.retention_policy gains source_floor_value and source_floor_unit (both or neither, only on a pack_default row: the period the
--    pack's source requires), anchor_event_b (the second event of later_of), anchor_link_relation and anchor_link_relation_b (the
--    registered relation of a linked_record_event). The two anchor CHECKs are NOT VALID: policies stored before this run under Run 3's
--    shape (later_of or linked with one event, never evaluated: the record is kept) stay as they are; every new row is checked.
-- 2. rules.retention_acknowledgment: the recorded acknowledgment of an organization override shorter than a source floor (who, why,
--    when; reason 10 to 1000). Written with the proposal (status pending); at approval it gets the policy id and the effective date
--    (applied), or it is withdrawn with the proposal. One pending acknowledgment per record type (a double submit is refused).
-- 3. rules.audit_covered_until(org_id, entity_id): the latest retain_until of the entity's stamp, or of the pack record it follows
--    (addendum, signature); null reads as keep. Every audit delete must call it (structural scan).
-- rules.tg_retention_stamp_monotonic is kept unchanged (D20): a stamp never falls; a shorter acknowledged setting reaches later stamps only.
-- Locks: ALTER TABLE ADD COLUMN (no rewrite) and NOT VALID constraints on rules.retention_policy; one new, empty table.

-- ---------------------------------------------------------------- 1. policy columns
ALTER TABLE rules.retention_policy ADD COLUMN source_floor_value integer;
ALTER TABLE rules.retention_policy ADD COLUMN source_floor_unit text;
ALTER TABLE rules.retention_policy ADD COLUMN anchor_event_b text
  CONSTRAINT ck_retention_policy_anchor_event_b_length CHECK (anchor_event_b IS NULL OR char_length(anchor_event_b) BETWEEN 1 AND 200);
ALTER TABLE rules.retention_policy ADD COLUMN anchor_link_relation text
  CONSTRAINT ck_retention_policy_anchor_link_relation_length CHECK (anchor_link_relation IS NULL OR char_length(anchor_link_relation) BETWEEN 1 AND 120);
ALTER TABLE rules.retention_policy ADD COLUMN anchor_link_relation_b text
  CONSTRAINT ck_retention_policy_anchor_link_relation_b_length CHECK (anchor_link_relation_b IS NULL OR char_length(anchor_link_relation_b) BETWEEN 1 AND 120);
-- the source floor: both columns or neither, a positive period, only on a pack default
ALTER TABLE rules.retention_policy ADD CONSTRAINT ck_retention_policy_source_floor CHECK (
  (source_floor_value IS NULL) = (source_floor_unit IS NULL)
  AND (source_floor_value IS NULL OR (scope = 'pack_default' AND source_floor_value > 0 AND source_floor_unit IN ('day','month','year'))));
-- a linked anchor names its relation; a later_of anchor names its second event (new rows; Run 3 rows kept, NOT VALID)
ALTER TABLE rules.retention_policy ADD CONSTRAINT ck_retention_policy_linked_relation CHECK (anchor_kind <> 'linked_record_event' OR anchor_link_relation IS NOT NULL) NOT VALID;
ALTER TABLE rules.retention_policy ADD CONSTRAINT ck_retention_policy_later_of_second CHECK (anchor_kind <> 'later_of' OR anchor_event_b IS NOT NULL) NOT VALID;

-- ---------------------------------------------------------------- 2. retention_acknowledgment
CREATE TABLE rules.retention_acknowledgment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  proposal_id uuid NOT NULL,
  policy_id uuid,
  floor_policy_id uuid NOT NULL,
  record_type_id uuid NOT NULL,
  floor_value integer CHECK (floor_value > 0) NOT NULL,
  floor_unit text CHECK (floor_unit IN ('day','month','year')) NOT NULL,
  set_value integer CHECK (set_value > 0) NOT NULL,
  set_unit text CHECK (set_unit IN ('day','month','year')) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 10 AND 1000) NOT NULL,
  acknowledged_by uuid NOT NULL,
  acknowledged_at timestamptz NOT NULL,
  effective_from date,
  status text DEFAULT 'pending' CHECK (status IN ('pending','applied','withdrawn')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT pk_retention_acknowledgment PRIMARY KEY (org_id, id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT uq_retention_acknowledgment_policy UNIQUE (org_id, policy_id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT uq_retention_acknowledgment_proposal UNIQUE (org_id, proposal_id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT ck_retention_acknowledgment_applied CHECK (
  (status = 'applied') = (policy_id IS NOT NULL AND effective_from IS NOT NULL));
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT fk_retention_acknowledgment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT fk_retention_acknowledgment_policy_id FOREIGN KEY (policy_id) REFERENCES rules.retention_policy (id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT fk_retention_acknowledgment_floor_policy_id FOREIGN KEY (floor_policy_id) REFERENCES rules.retention_policy (id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT fk_retention_acknowledgment_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE rules.retention_acknowledgment ADD CONSTRAINT fk_retention_acknowledgment_acknowledged_by FOREIGN KEY (org_id, acknowledged_by) REFERENCES app.app_user (org_id, id);
-- one pending acknowledged proposal per record type (PEN-15-AC7: a double submit is refused)
CREATE UNIQUE INDEX ux_retention_acknowledgment_pending ON rules.retention_acknowledgment (org_id, record_type_id) WHERE status = 'pending';
CREATE INDEX ix_retention_acknowledgment_policy_id ON rules.retention_acknowledgment (policy_id) WHERE policy_id IS NOT NULL;
CREATE INDEX ix_retention_acknowledgment_floor_policy_id ON rules.retention_acknowledgment (floor_policy_id);
CREATE INDEX ix_retention_acknowledgment_record_type_id ON rules.retention_acknowledgment (record_type_id);
CREATE INDEX ix_retention_acknowledgment_acknowledged_by ON rules.retention_acknowledgment (org_id, acknowledged_by);
ALTER TABLE rules.retention_acknowledgment ENABLE ROW LEVEL SECURITY;
ALTER TABLE rules.retention_acknowledgment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON rules.retention_acknowledgment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON rules.retention_acknowledgment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON rules.retention_acknowledgment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON rules.retention_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON rules.retention_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON rules.retention_acknowledgment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON rules.retention_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'proposal_id', 'floor_policy_id', 'record_type_id', 'floor_value', 'floor_unit', 'set_value', 'set_unit', 'reason', 'acknowledged_by', 'acknowledged_at', 'created_at', 'created_by');
-- append-only apart from one move: pending > applied (policy and effective date set) or pending > withdrawn (WW001 otherwise)
CREATE FUNCTION rules.tg_retention_acknowledgment_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status <> 'pending' OR NEW.status NOT IN ('applied','withdrawn')
     OR (NEW.status = 'withdrawn' AND (NEW.policy_id IS NOT NULL OR NEW.effective_from IS NOT NULL)) THEN
    RAISE EXCEPTION 'retention acknowledgment % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_retention_acknowledgment_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_retention_acknowledgment_state BEFORE UPDATE ON rules.retention_acknowledgment FOR EACH ROW EXECUTE FUNCTION rules.tg_retention_acknowledgment_state();

-- ---------------------------------------------------------------- 3. audit coverage
-- The latest retain_until that covers an entity's audit rows: its own stamp or the stamp of the pack record it follows. Null = keep.
CREATE FUNCTION rules.audit_covered_until(p_org_id uuid, p_entity_id uuid) RETURNS date LANGUAGE sql STABLE AS $$
  SELECT max(s.retain_until) FROM rules.retention_stamp s
  WHERE s.org_id = p_org_id
    AND (s.record_id = p_entity_id
      OR s.record_id IN (SELECT a.pack_record_id FROM app.pack_record_addendum a WHERE a.org_id = p_org_id AND a.id = p_entity_id)
      OR s.record_id IN (SELECT g.pack_record_id FROM app.record_signature g WHERE g.org_id = p_org_id AND g.id = p_entity_id))
$$;
REVOKE ALL ON FUNCTION rules.audit_covered_until(uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION rules.audit_covered_until(uuid, uuid) TO ww_app;
