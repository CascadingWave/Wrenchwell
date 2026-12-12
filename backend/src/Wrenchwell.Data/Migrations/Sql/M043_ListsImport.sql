-- M043 (Run 3 round R7a: WOM-07, WOM-21 AC2, WOM-44; Functional Spec Work Orders v1 sections 4.1, 7.4, 7.11 and 10.4;
-- Functional Spec Closeout v1 SL1 and 9.2 rule 7; R7a contract forks F128, F129 and F130). Additive only; M001-M042 are
-- not edited. No new table.
-- 1. app.work_order, the broke-into-schedule override (F128, WOM-07 AC4): broke_in_override_reason (1 to 1000),
--    broke_in_overridden_by (a user of the organization) and broke_in_overridden_at, all null or all set
--    (ck_work_order_broke_in_override), and an override always leaves a value in broke_into_schedule (true or false;
--    "Not evaluated" is null and is never the result of an override). The columns are ordinary order columns: while the
--    order is open they change like any other column; once it is Closed tg_work_order_closed_freeze seals them with the
--    rest of the row (they are not reopen columns). A second override overwrites the three columns; the history is the
--    audit event workorders.workorder.broke_in_overridden (old, new, reason, user).
-- 2. app.work_order.legacy_number (F130, spec 7.11): the historical import's duplicate key, 1 to 100 characters with no
--    leading or trailing blanks (so "A1" and "A1 " are never two keys), only on an imported order
--    (ck_work_order_legacy_number), unique per organization where set (ux_work_order_legacy_number; the same legacy
--    number in another organization is allowed). A re-imported duplicate is a 23505 the import maps to a row error; the
--    template warns and skips before it reaches the index.
-- 3. app.work_order, the import shape (F130): ck_work_order_imported: imported exactly when source = 'import', and an
--    imported order is always kpi_excluded. Every existing row has imported false and no source 'import', so the check
--    is added NOT VALID and then validated.
-- 4. tg_work_order_insert_guard (BEFORE INSERT on app.work_order; new; there was no INSERT trigger on the table): a
--    Closed order is never inserted (WW001) except by the historical import (WO17): imported (hence source 'import' and
--    kpi_excluded, item 3) with sealed_regulated written on load (the SL1 snapshot of the closeout level regulated_inspection
--    or the type setting regulated). An imported order is only ever inserted Closed or Cancelled (spec 7.11 "final
--    status"). Every other path reaches Closed through WO14 (an UPDATE of an open order, M041) and is unchanged.
-- 5. app.tg_work_order_closed_freeze (CREATE OR REPLACE of the M041 function; the trigger is unchanged): an imported
--    Closed order is sealed on load and read-only (Closeout SL1 and 9.2 rule 7; WOM-44 AC2 and AC4): no change at all,
--    the reopen included (WW001); corrections are addenda. Everything else is exactly M041.
-- 6. app.tg_work_order_child_sealed (CREATE OR REPLACE of the M042 function; no trigger changes): the M042 exceptions a
--    to d unchanged, plus exactly one more:
--    e. INSERT of a work_order_asset or work_order_other_cost row whose order is imported AND was inserted by the
--       current transaction (the import that loads it). "Inserted by the current transaction" is read from the order
--       row's xmin: a row this session can see whose inserting transaction is still in progress was inserted by this
--       transaction or one of its subtransactions (another session's uncommitted row is never visible), which also
--       covers the import's per-row savepoints. After the import commits, the order's children are sealed like any
--       other Closed order's. Never an UPDATE, never another child table (no closeout round, signature, time entry,
--       part line or step on an imported order).
-- 7. app.work_order_status_event: ck_work_order_status_event_import: the import transition (WO17) is always recorded
--    with actor_kind 'import' (NOT VALID then validated: no existing row has the transition).
-- 8. app.work_order_part_line.state gains not_used (F129, WOM-21 AC2: a cancel releases the planned lines);
--    work_order_part_line_state_check dropped and re-added under the same name, NOT VALID then validated (every
--    existing row satisfies the narrower rule; the M041 asset_status_event precedent). The child seal is unchanged: a
--    line changes only while its order is open, so the cancel marks the lines not_used BEFORE (or in the same
--    transaction as, before) any later Close; a cancelled order is not sealed by the database.
-- 9. platform.import_template_target_kind_check gains work_orders (the M020 pattern: dropped and re-added, same name).
--    The work_orders template row (version 1) is seeded by SystemSeeder.SeedImportTemplatesAsync from system-seed.json
--    import_templates, not here.
--
-- WRITE ORDER, historical import of one Closed order (WO17; one row of an import batch, inside the import's row
-- savepoint; the dry run is the same writes rolled back):
--   (1) INSERT app.work_order with every column final: status 'closed', imported true, source 'import', kpi_excluded
--       true, sealed_regulated (the snapshot), legacy_number, the completed and closed times, the cost columns
--       (other_cost and total_cost = the imported total, labor_cost 0 or null, parts_cost null, cost_frozen_at), number
--       and qr_code minted as usual. With EF: its own SaveChanges.
--   (2) INSERT the work_order_asset lines (sequence 1..n) and the one work_order_other_cost line "Imported total"
--       (category_id a value of the organization's other-cost category list, entered_by the importer). With EF: a second
--       SaveChanges (or the same one: EF inserts the principal first). Exception e above.
--   (3) INSERT the work_order_status_event: from_status null, to_status 'closed', transition 'import', actor_kind
--       'import' (actor_user_id the importer), occurred_at the closed time. Not sealed (M030).
--   (4) custom field values (app.custom_field_value is not sealed) and the audit.
--   NEVER: an UPDATE of the order after (1) (WW001, sealed), a work_order_closeout round or a signature (WW001: an
--   imported order is unsigned and has no round), or any child other than the asset lines and the other-cost line.
--   A Cancelled import follows the same order with status 'cancelled' (nothing is sealed).

-- ---------------------------------------------------------------- 1. the broke-into-schedule override (F128)
ALTER TABLE app.work_order ADD COLUMN broke_in_override_reason text CHECK (broke_in_override_reason IS NULL OR char_length(btrim(broke_in_override_reason)) BETWEEN 1 AND 1000);
ALTER TABLE app.work_order ADD COLUMN broke_in_overridden_by uuid;
ALTER TABLE app.work_order ADD COLUMN broke_in_overridden_at timestamptz;
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_broke_in_override CHECK (
  (broke_in_overridden_by IS NULL) = (broke_in_override_reason IS NULL)
  AND (broke_in_overridden_by IS NULL) = (broke_in_overridden_at IS NULL)
  AND (broke_in_overridden_by IS NULL OR broke_into_schedule IS NOT NULL)) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT ck_work_order_broke_in_override;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_broke_in_overridden_by FOREIGN KEY (org_id, broke_in_overridden_by) REFERENCES app.app_user (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_broke_in_overridden_by;
CREATE INDEX ix_work_order_broke_in_overridden_by ON app.work_order (org_id, broke_in_overridden_by) WHERE broke_in_overridden_by IS NOT NULL;

-- ---------------------------------------------------------------- 2. legacy_number (F130)
ALTER TABLE app.work_order ADD COLUMN legacy_number text CHECK (legacy_number IS NULL OR (char_length(legacy_number) BETWEEN 1 AND 100 AND legacy_number = btrim(legacy_number)));
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_legacy_number CHECK (legacy_number IS NULL OR imported) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT ck_work_order_legacy_number;
CREATE UNIQUE INDEX ux_work_order_legacy_number ON app.work_order (org_id, legacy_number) WHERE legacy_number IS NOT NULL;

-- ---------------------------------------------------------------- 3. the import shape (F130)
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_imported CHECK (imported = (source = 'import') AND (NOT imported OR kpi_excluded)) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT ck_work_order_imported;

-- ---------------------------------------------------------------- 4. tg_work_order_insert_guard
-- a Closed order is inserted only by the historical import (WO17), sealed on load with its regulated snapshot; an
-- imported order arrives Closed or Cancelled only
CREATE FUNCTION app.tg_work_order_insert_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status = 'closed' AND NOT NEW.imported THEN
    RAISE EXCEPTION 'a work order is closed through closeout; only the historical import inserts a Closed order' USING ERRCODE = 'WW001';
  END IF;
  IF NEW.imported AND NEW.status NOT IN ('closed','cancelled') THEN
    RAISE EXCEPTION 'an imported work order arrives Closed or Cancelled, not %', NEW.status USING ERRCODE = 'WW001';
  END IF;
  IF NEW.imported AND NEW.status = 'closed' AND NEW.sealed_regulated IS NULL THEN
    RAISE EXCEPTION 'an imported Closed work order is sealed on load: write sealed_regulated' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_insert_guard BEFORE INSERT ON app.work_order
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_insert_guard();

-- ---------------------------------------------------------------- 5. the freeze: an imported Closed order never changes
-- the M041 function with one change: an imported Closed order is read-only (no reopen). Everything else is as in M041.
CREATE OR REPLACE FUNCTION app.tg_work_order_closed_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  reopen_cols text[] := ARRAY['status','reopen_count','row_version','updated_at','updated_by'];
  regulated boolean;
BEGIN
  IF OLD.status <> 'closed' THEN
    RETURN NEW;
  END IF;
  IF OLD.imported THEN
    RAISE EXCEPTION 'an imported work order is sealed on load and cannot change; record an addendum' USING ERRCODE = 'WW001';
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

-- ---------------------------------------------------------------- 6. the child seal: exception e (the import's own children)
-- the M042 function with exception e added; every trigger that uses it is unchanged. The parent row is read FOR SHARE so
-- a close or reopen committing at the same moment is serialized with the child write.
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
  IF parent_status = 'closed' THEN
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
        -- e: the asset lines and the "Imported total" line of an imported order, in the transaction that loads it. The
        -- order row's xmin (32 bits) is widened to the full transaction id relative to this transaction's top-level id
        -- (age() is the wraparound-safe distance; a subtransaction's id is later than its top-level id, so the distance
        -- may be negative). A visible row whose inserting transaction is still in progress was inserted by this
        -- transaction or one of its subtransactions. An id the server cannot place (a frozen or very old xmin) is never
        -- "in progress": any error of the status lookup means no exception.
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
    RAISE EXCEPTION 'work order % is closed; its % rows cannot change (record an addendum)', NEW.work_order_id, TG_TABLE_NAME USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 7. the import transition is recorded as an import
ALTER TABLE app.work_order_status_event ADD CONSTRAINT ck_work_order_status_event_import CHECK (transition <> 'import' OR actor_kind = 'import') NOT VALID;
ALTER TABLE app.work_order_status_event VALIDATE CONSTRAINT ck_work_order_status_event_import;

-- ---------------------------------------------------------------- 8. part line state not_used (F129)
ALTER TABLE app.work_order_part_line DROP CONSTRAINT work_order_part_line_state_check;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT work_order_part_line_state_check CHECK (state IN ('planned','used','not_used')) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT work_order_part_line_state_check;

-- ---------------------------------------------------------------- 9. import template kind work_orders (F130)
ALTER TABLE platform.import_template DROP CONSTRAINT import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy','work_orders'));
