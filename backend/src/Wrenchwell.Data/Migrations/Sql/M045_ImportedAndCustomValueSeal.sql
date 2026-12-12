-- M045 (Run 3 Gate 4: CSE-13 and CSE-14, treated as Medium by the coordinator because both touch sealed regulated records;
-- WOM-44 AC2 and AC4 "imported is read-only"; Functional Spec Closeout v1 section 3 "A write against a sealed record fails in
-- the database even if the service were bypassed"). Additive only; M001-M044 are not edited. No new table, no grant change.
-- 1. app.tg_work_order_closed_freeze (CREATE OR REPLACE of the M043 function; the trigger is unchanged) (CSE-13): OLD.imported
--    is tested FIRST, before the status. An imported order is read-only at ANY status, Cancelled included: every UPDATE is
--    refused (WW001), in the loading transaction too (the import never updates the order after its INSERT, M043 write order
--    and WorkOrderImport.InsertImportedAsync; corrections are addenda). Until now an imported Cancelled order fell through the
--    "OLD.status <> 'closed'" early return. Everything else is exactly M043 (M041 for non-imported orders).
-- 2. app.tg_work_order_child_sealed (CREATE OR REPLACE of the M043 function; no trigger changes) (CSE-13): a child of an
--    imported order is sealed at ANY status, as a child of a Closed order is: the seal condition is now "the parent is closed
--    OR imported". The exceptions are the M042/M043 ones, unchanged: a. an addendum insert; b. a correction request insert
--    and its decision; c. an attachment insert with addendum_id; d. the insert of the signature an addendum names; e. the
--    asset lines and the "Imported total" line of an imported order in the transaction that loads it (order row xmin).
--    A non-imported Cancelled order is still not sealed by the database (unchanged).
-- 3. app.custom_field_value, work order values (CSE-14). M043 item 4 of its import write order says "app.custom_field_value is
--    not sealed"; that statement (M043 is frozen) no longer holds from this migration: tg_a_custom_field_value_sealed
--    (BEFORE INSERT OR UPDATE OR DELETE, new; named tg_a_... so it fires before tg_bump_row_version, tg_guard_retention_delete
--    and tg_immutable_keys and the seal is what a sealed write reports) refuses (WW001) any INSERT, UPDATE or DELETE of a
--    value with record_type 'work_order' whose order is Closed or imported. Both sides of an UPDATE are judged (record_type
--    and record_id are not immutable on this M008 table), so a value is never moved onto or off a sealed order. The order is
--    read FOR SHARE, so a close committing at the same moment is serialized with the value write (the PatchAsync race of
--    CSE-14: the service checks IsSealed, then writes value rows only, which the order's row version does not catch).
--    record_id is polymorphic (no key): a value naming no visible work order is not judged here. Other record types
--    (asset, location_node, work_request) are untouched. Allowed, as for every child: the reopen (the order goes to In
--    progress first, then values may change) and exception e (an INSERT in the transaction that loads an imported order;
--    the import writes no values today, so this only keeps the import's write set open as for its lines).
--    The M008 grants (SELECT, INSERT, UPDATE, DELETE to ww_app, DELETE retention-guarded) are NOT revoked: a grant change is an
--    Orchestrator ruling (I-1 class); the seal is by trigger only.

-- ---------------------------------------------------------------- 1. the freeze: imported is read-only at any status (CSE-13)
CREATE OR REPLACE FUNCTION app.tg_work_order_closed_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  reopen_cols text[] := ARRAY['status','reopen_count','row_version','updated_at','updated_by'];
  regulated boolean;
BEGIN
  IF OLD.imported THEN
    RAISE EXCEPTION 'an imported work order is sealed on load and cannot change; record an addendum' USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status <> 'closed' THEN
    RETURN NEW;
  END IF;
  IF OLD.sealed_regulated IS NOT NULL THEN
    regulated := OLD.sealed_regulated;
  ELSE
    regulated := OLD.closeout_level = 'regulated_inspection' OR EXISTS (
      SELECT 1 FROM app.work_order_type_setting s WHERE s.org_id = OLD.org_id AND s.type_value_id = OLD.type_id AND s.regulated);
  END IF;
  IF regulated THEN
    RAISE EXCEPTION 'a closed regulated work order cannot change; record an addendum' USING ERRCODE = 'WW001';
  END IF;
  IF NEW.status <> 'in_progress' OR NEW.reopen_count <> OLD.reopen_count + 1
     OR (to_jsonb(NEW) - reopen_cols) IS DISTINCT FROM (to_jsonb(OLD) - reopen_cols) THEN
    RAISE EXCEPTION 'a closed work order is sealed; only a reopen may change it (record an addendum otherwise)' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 2. the child seal: an imported parent seals at any status (CSE-13)
-- the M043 function with one change: the seal applies when the parent is closed OR imported; the exceptions a to e are as in
-- M043. The parent row is read FOR SHARE so a close or reopen committing at the same moment is serialized with the child write.
CREATE OR REPLACE FUNCTION app.tg_work_order_child_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  parent_status text;
  parent_imported boolean;
  parent_xmin xid;
  cur bigint;
  inserter bigint;
BEGIN
  SELECT w.status, w.imported, w.xmin INTO parent_status, parent_imported, parent_xmin
    FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.work_order_id FOR SHARE;
  IF parent_status = 'closed' OR coalesce(parent_imported, false) THEN
    IF TG_TABLE_NAME = 'work_order_addendum' THEN
      IF TG_OP = 'INSERT' THEN
        RETURN NEW;                                  -- a: an addendum
      END IF;
    ELSIF TG_TABLE_NAME = 'work_order_correction_request' THEN
      IF TG_OP = 'INSERT' THEN
        RETURN NEW;                                  -- b: a correction request
      ELSIF OLD.status = 'requested' AND NEW.status IN ('filed','declined') THEN
        RETURN NEW;                                  -- b: its decision (the table's trigger checks the rest)
      END IF;
    ELSIF TG_TABLE_NAME = 'work_order_attachment' THEN
      IF TG_OP = 'INSERT' AND NEW.addendum_id IS NOT NULL THEN
        RETURN NEW;                                  -- c: a file of an addendum of this order (fk_work_order_attachment_addendum_id)
      END IF;
    ELSIF TG_TABLE_NAME = 'signature' THEN
      IF TG_OP = 'INSERT' AND NEW.subject_type = 'work_order_addendum' AND EXISTS (
           SELECT 1 FROM app.work_order_addendum a
           WHERE a.org_id = NEW.org_id AND a.work_order_id = NEW.work_order_id AND a.id = NEW.subject_id AND a.signature_id = NEW.id) THEN
        RETURN NEW;                                  -- d: the signature an addendum of this order names
      END IF;
    ELSIF TG_TABLE_NAME IN ('work_order_asset','work_order_other_cost') THEN
      IF TG_OP = 'INSERT' AND parent_imported THEN
        -- e: the asset lines and the "Imported total" line of an imported order, in the transaction that loads it (M043:
        -- the order row's xmin widened against this transaction's id; any error of the status lookup means no exception)
        cur := pg_current_xact_id()::text::bigint;
        inserter := cur - age(parent_xmin);
        BEGIN
          IF inserter >= 3 AND pg_xact_status(inserter::text::xid8) = 'in progress' THEN
            RETURN NEW;
          END IF;
        EXCEPTION WHEN others THEN
          NULL;
        END;
      END IF;
    END IF;
    RAISE EXCEPTION 'work order % is closed or imported; its % rows cannot change (record an addendum)', NEW.work_order_id, TG_TABLE_NAME USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3. custom field values sealed with their work order (CSE-14)
CREATE FUNCTION app.tg_custom_field_value_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  org uuid;
  orders uuid[] := ARRAY[]::uuid[];
  rec uuid;
  parent_status text;
  parent_imported boolean;
  parent_xmin xid;
  cur bigint;
  inserter bigint;
  loading boolean;
BEGIN
  IF TG_OP = 'DELETE' THEN
    org := OLD.org_id;
  ELSE
    org := NEW.org_id;
  END IF;
  IF TG_OP IN ('UPDATE','DELETE') THEN
    IF OLD.record_type = 'work_order' THEN
      orders := orders || OLD.record_id;
    END IF;
  END IF;
  IF TG_OP IN ('INSERT','UPDATE') THEN
    IF NEW.record_type = 'work_order' THEN
      orders := orders || NEW.record_id;
    END IF;
  END IF;
  FOREACH rec IN ARRAY orders LOOP
    SELECT w.status, w.imported, w.xmin INTO parent_status, parent_imported, parent_xmin
      FROM app.work_order w WHERE w.org_id = org AND w.id = rec FOR SHARE;
    CONTINUE WHEN NOT FOUND;
    IF parent_status = 'closed' OR parent_imported THEN
      loading := false;
      IF TG_OP = 'INSERT' AND parent_imported THEN
        -- exception e (M043): an INSERT in the transaction that loads the imported order
        cur := pg_current_xact_id()::text::bigint;
        inserter := cur - age(parent_xmin);
        BEGIN
          loading := inserter >= 3 AND pg_xact_status(inserter::text::xid8) = 'in progress';
        EXCEPTION WHEN others THEN
          loading := false;
        END;
      END IF;
      IF NOT loading THEN
        RAISE EXCEPTION 'work order % is closed or imported; its custom field values cannot change (reopen it first, or record an addendum)', rec
          USING ERRCODE = 'WW001';
      END IF;
    END IF;
  END LOOP;
  IF TG_OP = 'DELETE' THEN
    RETURN OLD;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_custom_field_value_sealed BEFORE INSERT OR UPDATE OR DELETE ON app.custom_field_value
  FOR EACH ROW EXECUTE FUNCTION app.tg_custom_field_value_sealed();
