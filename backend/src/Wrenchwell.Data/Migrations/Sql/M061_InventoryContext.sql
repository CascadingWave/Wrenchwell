-- M061 (Run 5 round R2, inventory context: INV-02, INV-03, INV-04, INV-13, INV-15, INV-16, INV-17, WOM-21, PMS-17, PLN-06,
-- AST-20; Run 5 Architecture Addendum D8 to D13, D18, A1, A8; R2 build contract section 1). Additive only; M001-M060 are not
-- edited. No earlier function is replaced and no earlier trigger is re-created: tg_immutable_keys of work_order_part_line
-- (M039 list), pm_part_line (M049 list) and stock_reservation (M059 list) stand, the new columns are mutable. Nothing is
-- deleted and no existing value is rewritten (no UPDATE in this migration).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate, the common
-- audit columns, an index on every foreign key; mutable tables carry row_version with tg_bump_row_version and
-- tg_immutable_keys. All quantities are exact decimals: numeric(18,4) quantities, numeric(14,4) unit USD, numeric(14,2) USD.
-- 1. app.part_alternate (D8, INV-02): an alternate of a part, one_way (part may be replaced by alternate) or both; never
--    the part itself (ck_part_alternate_self); approved with who and when, all together (ck_part_alternate_approved); one
--    LIVE row per unordered pair (ux_part_alternate_live, 23505 -> alternate_pair_exists); removed (soft) with who and when.
--    tg_a_part_alternate_rules (WW001): a removed row is final; an approval is never withdrawn or rewritten (remove the row
--    instead). part_id and alternate_part_id immutable (WW003).
-- 2. app.part_class_suitability (D9, INV-03): a part is suitable or not for an asset class; one LIVE row per part and class
--    (ux_part_class_suitability_live); a clear is a soft remove (removed_at / removed_by together); the PUT flips
--    "suitable" on the live row or revives the cleared row of that part and class (no history kept on this row: the audit
--    events carry it; not a regulated record, so no final-state trigger). part_id and asset_class_id immutable. app.asset_class.parent_class_id (M008, key fk_asset_class_parent_class_id, no cycle by
--    ctrg_asset_class_no_cycle) carries the hierarchy for the spec 5.2 ancestor rule; no schema change is needed for it.
-- 3. app.part_attachment (D9, INV-04): a file of a part, kind photo | sds | other, title 1 to 200; is_primary only on a photo
--    (ck_part_attachment_primary), one live primary photo per part (ux_part_attachment_primary_photo); superseded (an SDS
--    replaced by a newer one) only on an sds (ck_part_attachment_superseded), one live current SDS per part
--    (ux_part_attachment_current_sds); removed (soft). tg_a_part_attachment_rules (WW001): a removed row is final; a
--    supersede is never undone. part_id, file_object_id and kind immutable. app.file_object.attached_to_type has NO value
--    CHECK (M003: a length 1 to 60 only, checked again here), so 'part' needs no widening.
-- 4. app.stock_transfer (D13, INV-13): number (numbering kind transfer, "TRF-" + 6 digits) unique per organization; from
--    and to storeroom (never the same, ck_stock_transfer_storerooms) with their site snapshots, each pair checked by a key
--    over (org_id, site_id, id) of stock_location; state draft | in_transit | received | cancelled with the shipped,
--    received and cancelled who-and-when exactly as the state says (ck_stock_transfer_state); cancel_reason only when
--    cancelled. tg_a_stock_transfer_rules (WW001): inserted as a draft; draft > in_transit | cancelled, in_transit >
--    received | cancelled only (ck_stock_transfer_transition); received and cancelled are final (ck_stock_transfer_final);
--    the destination changes only while draft (ck_stock_transfer_destination); a storeroom named on insert or change is an
--    active storeroom (ck_stock_transfer_storeroom). number, from_storeroom_id and from_site_id immutable (WW003).
-- 5. app.stock_transfer_line: part, from bin, to bin (never the same bin, ck_stock_transfer_line_bins), quantity shipped
--    > 0 (base unit), quantity received 0 to shipped (ck_stock_transfer_line_received), a shortfall reason exactly when less
--    was received than shipped (ck_stock_transfer_line_shortfall), the transfer_out and transfer_in ledger rows, the unit
--    cost snapshot; removed (soft; a draft line taken off the transfer, no DELETE) with who and when; one live line per
--    transfer, part and from bin (ux_stock_transfer_line_live). tg_a_stock_transfer_line_rules (WW001,
--    ck_stock_transfer_line_draft): a line is added, and its part, bins, quantity shipped and removal change, only while
--    the transfer is a draft (the ship / receive bookkeeping columns stay writable). transfer_id immutable.
-- 6. app.work_order_part_line (D12, WOM-21, INV-15, INV-17) gains unit_id (unit of the quantity), storeroom_id,
--    reserve_requested (a short reservation waits as backorder), substitution_reason and the substitution approval (who and
--    when together, ck_work_order_part_line_substitution; a reason only with substituted_for_part_id), review_state none |
--    open | linked | created | dismissed (default none; existing flagged lines keep 'none' and the application reads
--    review_flag AND review_state = 'none' as open; no data rewrite), the review decision who and when exactly when decided
--    (ck_work_order_part_line_review_decided), review_reason and line_cost_usd (>= 0). tg_work_order_child_sealed (M045
--    function) is unchanged: it refuses EVERY insert or update of a line of a closed or imported order whatever columns
--    change, so the new columns do not open a sealed line. A review decision on a sealed line is recorded in
--    app.part_line_review (item 7) and the line is not touched.
-- 7. app.part_line_review (A1, APPEND-ONLY): the review decision of a part line (linked | created | dismissed), the part
--    for linked / created, the reason (required for dismissed) (ck_part_line_review_outcome), who and when. ww_app holds
--    SELECT and INSERT only; platform.tg_reject_update (WW001), tg_reject_delete (WW002), tg_reject_truncate. Not sealed
--    with the order by design (it is the correction record of a sealed line).
-- 8. app.pm_part_line.unit_id (D18, PMS-17): the unit of the catalogue line, key to unit_of_measure.
-- 9. app.stock_reservation (D10): the M059 columns quantity, fulfilled_quantity, backorder_quantity, state,
--    released_reason, state_changed_at, work_order_part_line_id and pm_part_line_id stand, as does the partial index
--    ix_stock_reservation_part_storeroom (org_id, part_id, storeroom_id) WHERE state IN ('active','flagged_aged') (M059; not
--    created again). Added: released_by / released_at (together, only on a released reservation,
--    ck_stock_reservation_released_at), flagged_aged_at (set whenever the state is flagged_aged,
--    ck_stock_reservation_flagged_aged), work_order_id (the order of the line) and pm_cycle_id, each keyed.
-- Not here, by design: numbering kind 'transfer' exists since M059; no import target, no permission verb.
-- Locks: work_order_part_line, pm_part_line and stock_reservation: nullable columns or columns with a constant default
-- (catalog only, no rewrite, no row trigger fires); CHECKs and keys added NOT VALID and validated (SHARE UPDATE EXCLUSIVE
-- during one scan each, writes continue; flagged: work_order_part_line holds the part lines of Run 3 and Run 4 orders);
-- the partial indexes on the new columns index no rows but each CREATE INDEX scans its table once under a SHARE lock
-- that blocks writes for the scan (flagged: all three tables are small in every known environment). Every other object
-- is a new, empty table.

-- ---------------------------------------------------------------- 1. part_alternate (D8)
CREATE TABLE app.part_alternate (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  alternate_part_id uuid NOT NULL,
  direction text CHECK (direction IN ('one_way','both')) NOT NULL,
  approved boolean DEFAULT false NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 300),
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_alternate ADD CONSTRAINT pk_part_alternate PRIMARY KEY (org_id, id);
-- a part is never its own alternate (422 alternate_self)
ALTER TABLE app.part_alternate ADD CONSTRAINT ck_part_alternate_self CHECK (part_id <> alternate_part_id);
-- approved exactly with who and when
ALTER TABLE app.part_alternate ADD CONSTRAINT ck_part_alternate_approved CHECK (
  approved = (approved_by IS NOT NULL) AND (approved_by IS NULL) = (approved_at IS NULL));
ALTER TABLE app.part_alternate ADD CONSTRAINT ck_part_alternate_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.part_alternate ADD CONSTRAINT fk_part_alternate_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_alternate ADD CONSTRAINT fk_part_alternate_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_alternate ADD CONSTRAINT fk_part_alternate_alternate_part_id FOREIGN KEY (org_id, alternate_part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_alternate ADD CONSTRAINT fk_part_alternate_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.part_alternate ADD CONSTRAINT fk_part_alternate_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live row per unordered pair (422 alternate_pair_exists)
CREATE UNIQUE INDEX ux_part_alternate_live ON app.part_alternate (
  org_id, least(part_id, alternate_part_id), greatest(part_id, alternate_part_id)) WHERE removed_at IS NULL;
CREATE INDEX ix_part_alternate_part_id ON app.part_alternate (org_id, part_id);
CREATE INDEX ix_part_alternate_alternate_part_id ON app.part_alternate (org_id, alternate_part_id);
CREATE INDEX ix_part_alternate_approved_by ON app.part_alternate (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_part_alternate_removed_by ON app.part_alternate (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.part_alternate ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_alternate FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_alternate AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_alternate FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_alternate TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_alternate FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_alternate FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_alternate FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_alternate FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'alternate_part_id', 'created_at', 'created_by');

-- a removed alternate is final; an approval is never withdrawn or rewritten (WW001). Fires first (name order).
CREATE FUNCTION app.tg_part_alternate_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'part alternate % is removed and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF OLD.approved AND (NEW.approved, NEW.approved_by, NEW.approved_at) IS DISTINCT FROM (OLD.approved, OLD.approved_by, OLD.approved_at) THEN
    RAISE EXCEPTION 'part alternate %: an approval is not withdrawn or changed (remove the alternate instead)', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_alternate_approval_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_part_alternate_rules BEFORE UPDATE ON app.part_alternate
  FOR EACH ROW EXECUTE FUNCTION app.tg_part_alternate_rules();

-- ---------------------------------------------------------------- 2. part_class_suitability (D9)
CREATE TABLE app.part_class_suitability (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  asset_class_id uuid NOT NULL,
  suitable boolean NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_class_suitability ADD CONSTRAINT pk_part_class_suitability PRIMARY KEY (org_id, id);
ALTER TABLE app.part_class_suitability ADD CONSTRAINT ck_part_class_suitability_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.part_class_suitability ADD CONSTRAINT fk_part_class_suitability_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_class_suitability ADD CONSTRAINT fk_part_class_suitability_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_class_suitability ADD CONSTRAINT fk_part_class_suitability_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
ALTER TABLE app.part_class_suitability ADD CONSTRAINT fk_part_class_suitability_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live row per part and class (the PUT upsert target)
CREATE UNIQUE INDEX ux_part_class_suitability_live ON app.part_class_suitability (org_id, part_id, asset_class_id) WHERE removed_at IS NULL;
CREATE INDEX ix_part_class_suitability_part_id ON app.part_class_suitability (org_id, part_id);
CREATE INDEX ix_part_class_suitability_asset_class_id ON app.part_class_suitability (org_id, asset_class_id);
CREATE INDEX ix_part_class_suitability_removed_by ON app.part_class_suitability (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.part_class_suitability ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_class_suitability FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_class_suitability AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_class_suitability FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_class_suitability TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_class_suitability FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_class_suitability FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_class_suitability FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_class_suitability FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'asset_class_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. part_attachment (D9)
CREATE TABLE app.part_attachment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  file_object_id uuid NOT NULL,
  kind text CHECK (kind IN ('photo','sds','other')) NOT NULL,
  title text CHECK (title IS NULL OR char_length(btrim(title)) BETWEEN 1 AND 200),
  is_primary boolean DEFAULT false NOT NULL,
  superseded_at timestamptz,
  superseded_by uuid,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_attachment ADD CONSTRAINT pk_part_attachment PRIMARY KEY (org_id, id);
-- only a photo is the primary picture; only an SDS is superseded by a newer SDS
ALTER TABLE app.part_attachment ADD CONSTRAINT ck_part_attachment_primary CHECK (NOT is_primary OR kind = 'photo');
ALTER TABLE app.part_attachment ADD CONSTRAINT ck_part_attachment_superseded CHECK (
  (superseded_at IS NULL) = (superseded_by IS NULL) AND (superseded_at IS NULL OR kind = 'sds'));
ALTER TABLE app.part_attachment ADD CONSTRAINT ck_part_attachment_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.part_attachment ADD CONSTRAINT fk_part_attachment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_attachment ADD CONSTRAINT fk_part_attachment_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_attachment ADD CONSTRAINT fk_part_attachment_file_object_id FOREIGN KEY (org_id, file_object_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.part_attachment ADD CONSTRAINT fk_part_attachment_superseded_by FOREIGN KEY (org_id, superseded_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.part_attachment ADD CONSTRAINT fk_part_attachment_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one current SDS per part (a new one supersedes the old in the same transaction)
CREATE UNIQUE INDEX ux_part_attachment_current_sds ON app.part_attachment (org_id, part_id)
  WHERE kind = 'sds' AND superseded_at IS NULL AND removed_at IS NULL;
-- one primary photo per part
CREATE UNIQUE INDEX ux_part_attachment_primary_photo ON app.part_attachment (org_id, part_id)
  WHERE kind = 'photo' AND is_primary AND removed_at IS NULL;
CREATE INDEX ix_part_attachment_part_id ON app.part_attachment (org_id, part_id, created_at);
CREATE INDEX ix_part_attachment_file_object_id ON app.part_attachment (org_id, file_object_id);
CREATE INDEX ix_part_attachment_superseded_by ON app.part_attachment (org_id, superseded_by) WHERE superseded_by IS NOT NULL;
CREATE INDEX ix_part_attachment_removed_by ON app.part_attachment (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.part_attachment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_attachment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_attachment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_attachment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_attachment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_attachment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'part_id', 'file_object_id', 'kind', 'created_at', 'created_by');

-- a removed attachment is final; a superseded SDS stays superseded (WW001). Fires first (name order).
CREATE FUNCTION app.tg_part_attachment_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'part attachment % is removed and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF OLD.superseded_at IS NOT NULL AND (NEW.superseded_at, NEW.superseded_by) IS DISTINCT FROM (OLD.superseded_at, OLD.superseded_by) THEN
    RAISE EXCEPTION 'part attachment %: a superseded safety data sheet stays superseded', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_attachment_supersede_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_part_attachment_rules BEFORE UPDATE ON app.part_attachment
  FOR EACH ROW EXECUTE FUNCTION app.tg_part_attachment_rules();

-- ---------------------------------------------------------------- 4. stock_transfer (D13)
CREATE TABLE app.stock_transfer (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  from_storeroom_id uuid NOT NULL,
  to_storeroom_id uuid NOT NULL,
  from_site_id uuid NOT NULL,
  to_site_id uuid NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','in_transit','received','cancelled')) NOT NULL,
  reference text CHECK (reference IS NULL OR char_length(btrim(reference)) BETWEEN 1 AND 120),
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  shipped_at timestamptz,
  shipped_by uuid,
  received_at timestamptz,
  received_by uuid,
  cancelled_at timestamptz,
  cancelled_by uuid,
  cancel_reason text CHECK (cancel_reason IS NULL OR char_length(btrim(cancel_reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.stock_transfer ADD CONSTRAINT pk_stock_transfer PRIMARY KEY (org_id, id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT uq_stock_transfer_number UNIQUE (org_id, number);
ALTER TABLE app.stock_transfer ADD CONSTRAINT ck_stock_transfer_storerooms CHECK (from_storeroom_id <> to_storeroom_id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT ck_stock_transfer_shipped CHECK ((shipped_at IS NULL) = (shipped_by IS NULL));
ALTER TABLE app.stock_transfer ADD CONSTRAINT ck_stock_transfer_received CHECK ((received_at IS NULL) = (received_by IS NULL));
ALTER TABLE app.stock_transfer ADD CONSTRAINT ck_stock_transfer_cancelled CHECK (
  (cancelled_at IS NULL) = (cancelled_by IS NULL) AND (cancel_reason IS NULL OR cancelled_at IS NOT NULL));
-- the who-and-when columns follow the state (a cancel may come before or after the shipment)
ALTER TABLE app.stock_transfer ADD CONSTRAINT ck_stock_transfer_state CHECK (
  (state = 'draft' AND shipped_at IS NULL AND received_at IS NULL AND cancelled_at IS NULL)
  OR (state = 'in_transit' AND shipped_at IS NOT NULL AND received_at IS NULL AND cancelled_at IS NULL)
  OR (state = 'received' AND shipped_at IS NOT NULL AND received_at IS NOT NULL AND cancelled_at IS NULL)
  OR (state = 'cancelled' AND received_at IS NULL AND cancelled_at IS NOT NULL));
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_from_storeroom_id FOREIGN KEY (org_id, from_storeroom_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_to_storeroom_id FOREIGN KEY (org_id, to_storeroom_id) REFERENCES app.stock_location (org_id, id);
-- each site is the snapshot of its storeroom's site
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_from_site_id FOREIGN KEY (org_id, from_site_id, from_storeroom_id) REFERENCES app.stock_location (org_id, site_id, id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_to_site_id FOREIGN KEY (org_id, to_site_id, to_storeroom_id) REFERENCES app.stock_location (org_id, site_id, id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_shipped_by FOREIGN KEY (org_id, shipped_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_received_by FOREIGN KEY (org_id, received_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.stock_transfer ADD CONSTRAINT fk_stock_transfer_cancelled_by FOREIGN KEY (org_id, cancelled_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_stock_transfer_from_storeroom_id ON app.stock_transfer (org_id, from_storeroom_id);
CREATE INDEX ix_stock_transfer_to_storeroom_id ON app.stock_transfer (org_id, to_storeroom_id);
-- the list, filtered by site and state, newest first
CREATE INDEX ix_stock_transfer_from_site_id ON app.stock_transfer (org_id, from_site_id, state, created_at DESC);
CREATE INDEX ix_stock_transfer_to_site_id ON app.stock_transfer (org_id, to_site_id, state, created_at DESC);
CREATE INDEX ix_stock_transfer_state ON app.stock_transfer (org_id, state, created_at DESC);
-- "in transit" into a storeroom and the aged chip
CREATE INDEX ix_stock_transfer_in_transit ON app.stock_transfer (org_id, to_storeroom_id, shipped_at) WHERE state = 'in_transit';
CREATE INDEX ix_stock_transfer_shipped_by ON app.stock_transfer (org_id, shipped_by) WHERE shipped_by IS NOT NULL;
CREATE INDEX ix_stock_transfer_received_by ON app.stock_transfer (org_id, received_by) WHERE received_by IS NOT NULL;
CREATE INDEX ix_stock_transfer_cancelled_by ON app.stock_transfer (org_id, cancelled_by) WHERE cancelled_by IS NOT NULL;
ALTER TABLE app.stock_transfer ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.stock_transfer FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.stock_transfer AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.stock_transfer FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.stock_transfer TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.stock_transfer FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.stock_transfer FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.stock_transfer FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.stock_transfer FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'from_storeroom_id', 'from_site_id', 'created_at', 'created_by');

-- D13 at the database floor (WW001, labelled; the service checks first and answers 409): saved as a draft; the state moves
-- draft > in_transit | cancelled and in_transit > received | cancelled only; received and cancelled are final; the
-- destination changes only while draft; a storeroom named on insert or change is an active storeroom. Fires first.
CREATE FUNCTION app.tg_stock_transfer_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  s_kind text;
  s_status text;
  check_ids uuid[] := ARRAY[]::uuid[];
  sid uuid;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state <> 'draft' THEN
      RAISE EXCEPTION 'stock transfer %: a new transfer is saved as a draft', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transfer_transition';
    END IF;
    check_ids := ARRAY[NEW.from_storeroom_id, NEW.to_storeroom_id];
  ELSE
    IF OLD.state IN ('received','cancelled') THEN
      IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
        RAISE EXCEPTION 'stock transfer % is % and cannot change', OLD.number, OLD.state
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transfer_final';
      END IF;
      RETURN NEW;
    END IF;
    IF NEW.state IS DISTINCT FROM OLD.state AND NOT (
         (OLD.state = 'draft' AND NEW.state IN ('in_transit','cancelled'))
         OR (OLD.state = 'in_transit' AND NEW.state IN ('received','cancelled'))) THEN
      RAISE EXCEPTION 'stock transfer %: % cannot become %', OLD.number, OLD.state, NEW.state
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transfer_transition';
    END IF;
    IF (NEW.to_storeroom_id, NEW.to_site_id) IS DISTINCT FROM (OLD.to_storeroom_id, OLD.to_site_id) THEN
      IF OLD.state <> 'draft' THEN
        RAISE EXCEPTION 'stock transfer %: the destination is fixed once shipped', OLD.number
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transfer_destination';
      END IF;
      check_ids := ARRAY[NEW.to_storeroom_id];
    END IF;
  END IF;
  FOREACH sid IN ARRAY check_ids LOOP
    SELECT l.kind, l.status INTO s_kind, s_status FROM app.stock_location l WHERE l.org_id = NEW.org_id AND l.id = sid FOR SHARE;
    -- a missing storeroom is the key's error (23503)
    IF FOUND AND (s_kind <> 'storeroom' OR s_status <> 'active') THEN
      RAISE EXCEPTION 'stock transfer %: stock moves between active storerooms', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transfer_storeroom';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_stock_transfer_rules BEFORE INSERT OR UPDATE ON app.stock_transfer
  FOR EACH ROW EXECUTE FUNCTION app.tg_stock_transfer_rules();

-- ---------------------------------------------------------------- 5. stock_transfer_line
CREATE TABLE app.stock_transfer_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  transfer_id uuid NOT NULL,
  part_id uuid NOT NULL,
  from_bin_id uuid NOT NULL,
  to_bin_id uuid NOT NULL,
  quantity_shipped numeric(18,4) CHECK (quantity_shipped > 0) NOT NULL,
  quantity_received numeric(18,4) CHECK (quantity_received IS NULL OR quantity_received >= 0),
  shortfall_reason_code_id uuid,
  out_transaction_id uuid,
  in_transaction_id uuid,
  unit_cost_usd numeric(14,4) CHECK (unit_cost_usd IS NULL OR unit_cost_usd >= 0),
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT pk_stock_transfer_line PRIMARY KEY (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT ck_stock_transfer_line_bins CHECK (from_bin_id <> to_bin_id);
-- never more received than shipped
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT ck_stock_transfer_line_received CHECK (quantity_received IS NULL OR quantity_received <= quantity_shipped);
-- a shortfall carries its reason, and a reason belongs to a shortfall (422 shortfall_reason_required)
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT ck_stock_transfer_line_shortfall CHECK (
  (shortfall_reason_code_id IS NOT NULL) = (quantity_received IS NOT NULL AND quantity_received < quantity_shipped));
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT ck_stock_transfer_line_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_transfer_id FOREIGN KEY (org_id, transfer_id) REFERENCES app.stock_transfer (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_from_bin_id FOREIGN KEY (org_id, from_bin_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_to_bin_id FOREIGN KEY (org_id, to_bin_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_shortfall_reason_code_id FOREIGN KEY (org_id, shortfall_reason_code_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_out_transaction_id FOREIGN KEY (org_id, out_transaction_id) REFERENCES app.stock_transaction (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_in_transaction_id FOREIGN KEY (org_id, in_transaction_id) REFERENCES app.stock_transaction (org_id, id);
ALTER TABLE app.stock_transfer_line ADD CONSTRAINT fk_stock_transfer_line_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live line per transfer, part and source bin
CREATE UNIQUE INDEX ux_stock_transfer_line_live ON app.stock_transfer_line (org_id, transfer_id, part_id, from_bin_id) WHERE removed_at IS NULL;
CREATE INDEX ix_stock_transfer_line_transfer_id ON app.stock_transfer_line (org_id, transfer_id);
-- the in-transit quantity of a part (the parts list)
CREATE INDEX ix_stock_transfer_line_part_id ON app.stock_transfer_line (org_id, part_id);
CREATE INDEX ix_stock_transfer_line_from_bin_id ON app.stock_transfer_line (org_id, from_bin_id);
CREATE INDEX ix_stock_transfer_line_to_bin_id ON app.stock_transfer_line (org_id, to_bin_id);
CREATE INDEX ix_stock_transfer_line_shortfall_reason_code_id ON app.stock_transfer_line (org_id, shortfall_reason_code_id) WHERE shortfall_reason_code_id IS NOT NULL;
CREATE INDEX ix_stock_transfer_line_out_transaction_id ON app.stock_transfer_line (org_id, out_transaction_id) WHERE out_transaction_id IS NOT NULL;
CREATE INDEX ix_stock_transfer_line_in_transaction_id ON app.stock_transfer_line (org_id, in_transaction_id) WHERE in_transaction_id IS NOT NULL;
CREATE INDEX ix_stock_transfer_line_removed_by ON app.stock_transfer_line (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.stock_transfer_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.stock_transfer_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.stock_transfer_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.stock_transfer_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.stock_transfer_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.stock_transfer_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.stock_transfer_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.stock_transfer_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.stock_transfer_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'transfer_id', 'created_at', 'created_by');

-- a line is added, and its part, bins, quantity shipped and removal change, only while the transfer is a draft (WW001); the
-- ship and receive bookkeeping (ledger rows, cost, quantity received, shortfall reason) is written by the service in any
-- order relative to the transfer row. The transfer row is read FOR SHARE so a ship committing at the same moment is
-- serialized with the line write. Fires first (name order).
CREATE FUNCTION app.tg_stock_transfer_line_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE t_state text;
BEGIN
  IF TG_OP = 'UPDATE' AND (NEW.part_id, NEW.from_bin_id, NEW.to_bin_id, NEW.quantity_shipped, NEW.removed_at, NEW.removed_by)
       IS NOT DISTINCT FROM (OLD.part_id, OLD.from_bin_id, OLD.to_bin_id, OLD.quantity_shipped, OLD.removed_at, OLD.removed_by) THEN
    RETURN NEW;
  END IF;
  SELECT t.state INTO t_state FROM app.stock_transfer t WHERE t.org_id = NEW.org_id AND t.id = NEW.transfer_id FOR SHARE;
  -- a missing transfer is the key's error (23503)
  IF FOUND AND t_state <> 'draft' THEN
    RAISE EXCEPTION 'stock transfer line %: the lines of a transfer change only while it is a draft', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transfer_line_draft';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_stock_transfer_line_rules BEFORE INSERT OR UPDATE ON app.stock_transfer_line
  FOR EACH ROW EXECUTE FUNCTION app.tg_stock_transfer_line_rules();

-- ---------------------------------------------------------------- 6. work_order_part_line (D12)
ALTER TABLE app.work_order_part_line ADD COLUMN unit_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN storeroom_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN reserve_requested boolean DEFAULT false NOT NULL;
ALTER TABLE app.work_order_part_line ADD COLUMN substitution_reason text;
ALTER TABLE app.work_order_part_line ADD COLUMN substitution_approved_by uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN substitution_approved_at timestamptz;
ALTER TABLE app.work_order_part_line ADD COLUMN review_state text DEFAULT 'none' NOT NULL;
ALTER TABLE app.work_order_part_line ADD COLUMN review_decided_by uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN review_decided_at timestamptz;
ALTER TABLE app.work_order_part_line ADD COLUMN review_reason text;
ALTER TABLE app.work_order_part_line ADD COLUMN line_cost_usd numeric(14,2);
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_review_state CHECK (
  review_state IN ('none','open','linked','created','dismissed')) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_review_state;
-- the decision's who and when exactly when the review is decided
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_review_decided CHECK (
  (review_decided_by IS NULL) = (review_decided_at IS NULL)
  AND (review_decided_at IS NOT NULL) = (review_state IN ('linked','created','dismissed'))) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_review_decided;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_review_reason CHECK (
  review_reason IS NULL OR char_length(btrim(review_reason)) BETWEEN 1 AND 500) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_review_reason;
-- a substitution reason belongs to a substituted line; its approval names who and when together
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_substitution CHECK (
  (substitution_reason IS NULL OR (substituted_for_part_id IS NOT NULL AND char_length(btrim(substitution_reason)) BETWEEN 1 AND 500))
  AND (substitution_approved_by IS NULL) = (substitution_approved_at IS NULL)
  AND (substitution_approved_by IS NULL OR substituted_for_part_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_substitution;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_line_cost CHECK (line_cost_usd IS NULL OR line_cost_usd >= 0) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_line_cost;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_unit_id FOREIGN KEY (org_id, unit_id) REFERENCES app.unit_of_measure (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_unit_id;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_storeroom_id FOREIGN KEY (org_id, storeroom_id) REFERENCES app.stock_location (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_storeroom_id;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_substitution_approved_by FOREIGN KEY (org_id, substitution_approved_by) REFERENCES app.app_user (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_substitution_approved_by;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_review_decided_by FOREIGN KEY (org_id, review_decided_by) REFERENCES app.app_user (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_review_decided_by;
CREATE INDEX ix_work_order_part_line_unit_id ON app.work_order_part_line (org_id, unit_id) WHERE unit_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_storeroom_id ON app.work_order_part_line (org_id, storeroom_id) WHERE storeroom_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_substitution_approved_by ON app.work_order_part_line (org_id, substitution_approved_by) WHERE substitution_approved_by IS NOT NULL;
CREATE INDEX ix_work_order_part_line_review_decided_by ON app.work_order_part_line (org_id, review_decided_by) WHERE review_decided_by IS NOT NULL;
-- the "Decided" tab of Parts to review
CREATE INDEX ix_work_order_part_line_review_decided ON app.work_order_part_line (org_id, review_decided_at DESC) WHERE review_decided_at IS NOT NULL;

-- ---------------------------------------------------------------- 7. part_line_review (A1, append-only)
CREATE TABLE app.part_line_review (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_part_line_id uuid NOT NULL,
  outcome text CHECK (outcome IN ('linked','created','dismissed')) NOT NULL,
  part_id uuid,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500),
  decided_by uuid NOT NULL,
  decided_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.part_line_review ADD CONSTRAINT pk_part_line_review PRIMARY KEY (org_id, id);
-- linked and created name the part; a dismissal gives its reason (422 reason_required)
ALTER TABLE app.part_line_review ADD CONSTRAINT ck_part_line_review_outcome CHECK (
  (outcome IN ('linked','created') AND part_id IS NOT NULL)
  OR (outcome = 'dismissed' AND part_id IS NULL AND reason IS NOT NULL));
ALTER TABLE app.part_line_review ADD CONSTRAINT fk_part_line_review_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_line_review ADD CONSTRAINT fk_part_line_review_work_order_part_line_id FOREIGN KEY (org_id, work_order_part_line_id) REFERENCES app.work_order_part_line (org_id, id);
ALTER TABLE app.part_line_review ADD CONSTRAINT fk_part_line_review_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_line_review ADD CONSTRAINT fk_part_line_review_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_part_line_review_work_order_part_line_id ON app.part_line_review (org_id, work_order_part_line_id, decided_at);
CREATE INDEX ix_part_line_review_part_id ON app.part_line_review (org_id, part_id) WHERE part_id IS NOT NULL;
CREATE INDEX ix_part_line_review_decided_by ON app.part_line_review (org_id, decided_by);
CREATE INDEX ix_part_line_review_decided_at ON app.part_line_review (org_id, decided_at DESC);
ALTER TABLE app.part_line_review ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_line_review FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_line_review AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_line_review FROM PUBLIC;
GRANT SELECT, INSERT ON app.part_line_review TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.part_line_review FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_line_review FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_line_review FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 8. pm_part_line.unit_id (D18)
ALTER TABLE app.pm_part_line ADD COLUMN unit_id uuid;
ALTER TABLE app.pm_part_line ADD CONSTRAINT fk_pm_part_line_unit_id FOREIGN KEY (org_id, unit_id) REFERENCES app.unit_of_measure (org_id, id) NOT VALID;
ALTER TABLE app.pm_part_line VALIDATE CONSTRAINT fk_pm_part_line_unit_id;
CREATE INDEX ix_pm_part_line_unit_id ON app.pm_part_line (org_id, unit_id) WHERE unit_id IS NOT NULL;

-- ---------------------------------------------------------------- 9. stock_reservation additions (D10)
ALTER TABLE app.stock_reservation ADD COLUMN released_by uuid;
ALTER TABLE app.stock_reservation ADD COLUMN released_at timestamptz;
ALTER TABLE app.stock_reservation ADD COLUMN flagged_aged_at timestamptz;
ALTER TABLE app.stock_reservation ADD COLUMN work_order_id uuid;
ALTER TABLE app.stock_reservation ADD COLUMN pm_cycle_id uuid;
-- the release names who and when together, on a released reservation only
ALTER TABLE app.stock_reservation ADD CONSTRAINT ck_stock_reservation_released_at CHECK (
  (released_by IS NULL) = (released_at IS NULL) AND (released_at IS NULL OR state = 'released')) NOT VALID;
ALTER TABLE app.stock_reservation VALIDATE CONSTRAINT ck_stock_reservation_released_at;
-- a flagged-aged reservation says when it was flagged (the time stays when it later moves on)
ALTER TABLE app.stock_reservation ADD CONSTRAINT ck_stock_reservation_flagged_aged CHECK (state <> 'flagged_aged' OR flagged_aged_at IS NOT NULL) NOT VALID;
ALTER TABLE app.stock_reservation VALIDATE CONSTRAINT ck_stock_reservation_flagged_aged;
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_released_by FOREIGN KEY (org_id, released_by) REFERENCES app.app_user (org_id, id) NOT VALID;
ALTER TABLE app.stock_reservation VALIDATE CONSTRAINT fk_stock_reservation_released_by;
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id) NOT VALID;
ALTER TABLE app.stock_reservation VALIDATE CONSTRAINT fk_stock_reservation_work_order_id;
ALTER TABLE app.stock_reservation ADD CONSTRAINT fk_stock_reservation_pm_cycle_id FOREIGN KEY (org_id, pm_cycle_id) REFERENCES app.pm_cycle (org_id, id) NOT VALID;
ALTER TABLE app.stock_reservation VALIDATE CONSTRAINT fk_stock_reservation_pm_cycle_id;
CREATE INDEX ix_stock_reservation_released_by ON app.stock_reservation (org_id, released_by) WHERE released_by IS NOT NULL;
-- release for an order (cancel, close, PM skip)
CREATE INDEX ix_stock_reservation_work_order_id ON app.stock_reservation (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_stock_reservation_pm_cycle_id ON app.stock_reservation (org_id, pm_cycle_id) WHERE pm_cycle_id IS NOT NULL;
