-- M008 hand-written controls: asset and class hierarchy guards (PDM section 5 H7, H9, H10) and freezes.
-- H10: no retire/dispose while an active child exists; no active child under a retired parent
CREATE FUNCTION app.ctrg_asset_retire_children() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status IN ('retired', 'disposed') AND EXISTS (SELECT 1 FROM app.asset c WHERE c.org_id = NEW.org_id
      AND c.parent_asset_id = NEW.id AND c.status NOT IN ('retired', 'disposed')) THEN
    RAISE EXCEPTION 'asset % cannot be retired or disposed while an active child asset exists', NEW.id USING ERRCODE = '23514';
  END IF;
  IF NEW.parent_asset_id IS NOT NULL AND NEW.status NOT IN ('retired', 'disposed') AND EXISTS (SELECT 1 FROM app.asset p
      WHERE p.org_id = NEW.org_id AND p.id = NEW.parent_asset_id AND p.status IN ('retired', 'disposed')) THEN
    RAISE EXCEPTION 'asset % cannot be active under a retired or disposed parent', NEW.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_asset_retire_children AFTER INSERT OR UPDATE OF status, parent_asset_id ON app.asset
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_asset_retire_children();

-- H9: class parent cycles
CREATE FUNCTION app.ctrg_asset_class_no_cycle() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.parent_class_id IS NOT NULL AND EXISTS (
    WITH RECURSIVE up(id, parent_class_id) AS (
      SELECT c.id, c.parent_class_id FROM app.asset_class c WHERE c.org_id = NEW.org_id AND c.id = NEW.parent_class_id
      UNION
      SELECT c.id, c.parent_class_id FROM app.asset_class c JOIN up ON c.org_id = NEW.org_id AND c.id = up.parent_class_id)
    SELECT 1 FROM up WHERE up.id = NEW.id) THEN
    RAISE EXCEPTION 'asset class % would form a cycle', NEW.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_asset_class_no_cycle AFTER INSERT OR UPDATE OF parent_class_id ON app.asset_class
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_asset_class_no_cycle();

-- H7 for the equipment tree
CREATE FUNCTION app.ctrg_asset_closure_matches_parent() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE expected int; actual int; total int;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM app.asset_closure c WHERE c.org_id = NEW.org_id AND c.ancestor_id = NEW.id AND c.descendant_id = NEW.id AND c.depth = 0) THEN
    RAISE EXCEPTION 'asset % has no closure self row', NEW.id USING ERRCODE = '23514';
  END IF;
  SELECT count(*) INTO total FROM app.asset_closure c WHERE c.org_id = NEW.org_id AND c.descendant_id = NEW.id AND c.depth > 0;
  IF NEW.parent_asset_id IS NOT NULL THEN
    SELECT count(*) INTO expected FROM app.asset_closure c WHERE c.org_id = NEW.org_id AND c.descendant_id = NEW.parent_asset_id;
    SELECT count(*) INTO actual FROM app.asset_closure c WHERE c.org_id = NEW.org_id AND c.descendant_id = NEW.id AND c.depth > 0
      AND EXISTS (SELECT 1 FROM app.asset_closure p WHERE p.org_id = NEW.org_id AND p.descendant_id = NEW.parent_asset_id
                  AND p.ancestor_id = c.ancestor_id AND p.depth = c.depth - 1);
    IF expected <> actual OR actual <> total THEN
      RAISE EXCEPTION 'asset % ancestor set does not equal its parent ancestors plus parent', NEW.id USING ERRCODE = '23514';
    END IF;
  ELSIF total > 0 THEN
    RAISE EXCEPTION 'top-level asset % has ancestors in closure', NEW.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_asset_closure_matches_parent AFTER INSERT OR UPDATE OF parent_asset_id ON app.asset
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_asset_closure_matches_parent();

-- data_kind is frozen once values exist
CREATE FUNCTION app.tg_custom_field_kind_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.data_kind IS DISTINCT FROM OLD.data_kind AND EXISTS (SELECT 1 FROM app.custom_field_value v
      WHERE v.org_id = OLD.org_id AND v.definition_id = OLD.id) THEN
    RAISE EXCEPTION 'custom field kind cannot change once values exist' USING ERRCODE = 'WW003';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_custom_field_kind_freeze BEFORE UPDATE ON app.custom_field_definition
  FOR EACH ROW EXECUTE FUNCTION app.tg_custom_field_kind_freeze();

-- a completed transfer is frozen; corrections are a further transfer
CREATE FUNCTION app.tg_transfer_completed_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'completed' THEN
    RAISE EXCEPTION 'a completed transfer cannot change; record a further transfer' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_transfer_completed_freeze BEFORE UPDATE ON app.asset_transfer
  FOR EACH ROW EXECUTE FUNCTION app.tg_transfer_completed_freeze();
