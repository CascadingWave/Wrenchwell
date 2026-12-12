-- M217 (Run 13 round R3, Pack B Fleet maintenance, retention and periodic inspection; Functional Spec Fleet R3 section 2; Addendum FL6,
-- FL36; build contract r3_contract.md items 4 and 5; rulings F1200, F1203, F1223). Additive and relaxing only: M001-M130 and M200-M216 are
-- not edited.
-- 1. rules.retention_anchor_stamp (FLT-21, FLT-22; seam P6 of the R3 tests): one anchor stamp per record and clock slot. The Run 9
--    rules.retention_stamp is unique per record (uq_retention_stamp_record) and cannot hold two slots, so the slot anchors get their own
--    table (the spec's default design). A row records that the anchor of policy slot clock_slot (1 or 2) of record record_id (of type
--    record_type_id; a core table row such as a work order, an inspection record or an inspection instance, or a pack record) is present:
--    anchor_event (the anchor the policy names, for example closed, asset.disposed or pack_record.field:inspection_date, 1 to 200
--    characters like rules.retention_policy.anchor_event) and anchor_date (site-local date). The end date of a slot is not stored: it is
--    the anchor date plus the period of the slot's applicable policy (as-of), so an org override or a newer pack version never leaves a
--    stale end date here; the effective end (the longest slot) is what rules.retention_stamp.retain_until carries, which stays the
--    eligibility record (monotonic, M006 / M094, unchanged). A missing anchor is no row ("no end date", never eligible).
--    record_id names its record by id with no FK (a polymorphic key across tables, the rules.retention_stamp pattern; RLS makes a foreign
--    id invisible). One stamp per (record type, record, slot) (uq_retention_anchor_stamp_slot; two concurrent passes: one wins, the other
--    23505, read as already stamped). The identity (record type, record, slot, anchor event) never changes (tg_immutable_keys, WW003);
--    anchor_date may only move LATER (a corrected disposal date later than the stamped one), never earlier (tg_a_retention_anchor_stamp_forward,
--    WW002, the rules.tg_retention_stamp_monotonic rule of M006), so a retention end can grow and never shrink. Never deleted: no DELETE
--    grant, tg_reject_delete (WW002) and tg_reject_truncate for the owner too.
--    Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK. Registration:
--    docs/audit/table-registration.md exemption "derived or cache" (a stamp derived from records that are themselves retained and audited;
--    the stamp's own event is records.retentionstamp.anchored on the record), so no record type in system-seed.json.
-- 2. rules.retention_policy (FL6, FL36; contract 4):
--    a. clock_slot smallint NOT NULL DEFAULT 1, CHECK 1 to 2: the clock a policy row belongs to. Every existing row keeps slot 1 (its meaning
--       is unchanged). Evaluation keeps the longest applicable slot (service).
--    b. applies_to_class_code text NULL (1 to 120, the length of app.asset_class.pack_item_code, M127): a policy on a core type (work_order,
--       inspection_record, inspection_instance) that applies only to records of assets of that pack class code (vehicle). Null applies to
--       every record of the type (every existing row).
--    c. the version key: M006 uq_retention_policy_version (org_id, record_type_id, scope, version) NULLS NOT DISTINCT is replaced by
--       uq_retention_policy_slot_version (org_id, record_type_id, scope, clock_slot, applies_to_class_code, version) NULLS NOT DISTINCT, so
--       each slot (and each class filter) of a type and scope numbers its own versions from 1. RELAXING only: every pair of existing rows that
--       differed on the old key differs on the new one (all existing rows are slot 1, class null), so the build cannot fail; no code names the
--       old index. The table stays append-only (tg_reject_update, M006, unchanged); both new columns are written at insert.
-- Locks: one new, empty table. On rules.retention_policy (a small configuration table): ADD COLUMN with a constant default or nullable
-- (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan without rewrite); DROP INDEX and CREATE UNIQUE INDEX
-- take a short ACCESS EXCLUSIVE / SHARE lock on the small table.

-- ---------------------------------------------------------------- 1. retention_anchor_stamp
CREATE TABLE rules.retention_anchor_stamp (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type_id uuid NOT NULL,
  record_id uuid NOT NULL,
  clock_slot smallint CHECK (clock_slot BETWEEN 1 AND 2) NOT NULL,
  anchor_event text CHECK (char_length(btrim(anchor_event)) BETWEEN 1 AND 200) NOT NULL,
  anchor_date date NOT NULL,
  stamped_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE rules.retention_anchor_stamp ADD CONSTRAINT pk_retention_anchor_stamp PRIMARY KEY (org_id, id);
-- one stamp per record type, record and clock slot (a concurrent second stamp: 23505, already stamped)
ALTER TABLE rules.retention_anchor_stamp ADD CONSTRAINT uq_retention_anchor_stamp_slot UNIQUE (org_id, record_type_id, record_id, clock_slot);
ALTER TABLE rules.retention_anchor_stamp ADD CONSTRAINT fk_retention_anchor_stamp_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE rules.retention_anchor_stamp ADD CONSTRAINT fk_retention_anchor_stamp_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
CREATE INDEX ix_retention_anchor_stamp_record_type_id ON rules.retention_anchor_stamp (record_type_id);
CREATE INDEX ix_retention_anchor_stamp_record_id ON rules.retention_anchor_stamp (org_id, record_id);
ALTER TABLE rules.retention_anchor_stamp ENABLE ROW LEVEL SECURITY;
ALTER TABLE rules.retention_anchor_stamp FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON rules.retention_anchor_stamp AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON rules.retention_anchor_stamp FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON rules.retention_anchor_stamp TO ww_app; -- never deleted: no DELETE for the app role
-- the anchor date of a stamp only moves later, never earlier (a retention end grows, never shrinks; the M006 monotonic rule, WW002)
CREATE FUNCTION rules.tg_retention_anchor_stamp_forward() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.anchor_date < OLD.anchor_date THEN
    RAISE EXCEPTION 'retention anchor stamp %: anchor_date cannot move earlier (% -> %)', OLD.id, OLD.anchor_date, NEW.anchor_date USING ERRCODE = 'WW002', CONSTRAINT = 'ck_retention_anchor_stamp_forward';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_retention_anchor_stamp_forward BEFORE UPDATE ON rules.retention_anchor_stamp FOR EACH ROW EXECUTE FUNCTION rules.tg_retention_anchor_stamp_forward();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON rules.retention_anchor_stamp FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON rules.retention_anchor_stamp FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON rules.retention_anchor_stamp FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON rules.retention_anchor_stamp FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'record_type_id', 'record_id', 'clock_slot', 'anchor_event', 'stamped_at', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2a. retention_policy clock_slot
ALTER TABLE rules.retention_policy ADD COLUMN clock_slot smallint DEFAULT 1 NOT NULL;
ALTER TABLE rules.retention_policy ADD CONSTRAINT ck_retention_policy_clock_slot CHECK (clock_slot BETWEEN 1 AND 2) NOT VALID;
ALTER TABLE rules.retention_policy VALIDATE CONSTRAINT ck_retention_policy_clock_slot;

-- ---------------------------------------------------------------- 2b. retention_policy applies_to_class_code
ALTER TABLE rules.retention_policy ADD COLUMN applies_to_class_code text;
ALTER TABLE rules.retention_policy ADD CONSTRAINT ck_retention_policy_applies_to_class_code CHECK (
  applies_to_class_code IS NULL OR char_length(applies_to_class_code) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE rules.retention_policy VALIDATE CONSTRAINT ck_retention_policy_applies_to_class_code;

-- ---------------------------------------------------------------- 2c. retention_policy version key per slot and class (relaxed)
CREATE UNIQUE INDEX uq_retention_policy_slot_version ON rules.retention_policy (org_id, record_type_id, scope, clock_slot, applies_to_class_code, version) NULLS NOT DISTINCT;
DROP INDEX rules.uq_retention_policy_version;
CREATE INDEX ix_retention_policy_slot_asof ON rules.retention_policy (record_type_id, clock_slot, effective_from DESC) INCLUDE (period_value, period_unit, version, org_id, applies_to_class_code);
