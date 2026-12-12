-- M009 hand-written controls: a meter's unit is fixed once readings exist.
CREATE FUNCTION app.tg_meter_unit_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.unit_value_id IS DISTINCT FROM OLD.unit_value_id AND EXISTS (SELECT 1 FROM app.meter_reading r
      WHERE r.org_id = OLD.org_id AND r.meter_id = OLD.id) THEN
    RAISE EXCEPTION 'meter unit cannot change once readings exist; start a new meter' USING ERRCODE = 'WW003';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_meter_unit_freeze BEFORE UPDATE ON app.meter
  FOR EACH ROW EXECUTE FUNCTION app.tg_meter_unit_freeze();
