-- M111 (Run 9 Gate 4 fix loop, finding S8, Orchestrator ruling K761; migration range M110 to M119). Additive only: one trigger function and two
-- BEFORE INSERT triggers; no table, column, constraint or grant changes, no existing row is read or rewritten.
-- K740 (PEN-51-AC6, DE4): the signed_at of a signature is the database clock of the signing. The application already sets it from the database
-- clock (DbClock); this is the database floor under it: an INSERT into app.signature (work order signatures) or app.record_signature (pack
-- record, certification and permit slot signatures) whose signed_at is missing or further than 120 seconds from clock_timestamp() is refused
-- (SQLSTATE 23514, check_violation), so a direct write by the application role cannot back-date or post-date a signature. The 120 seconds is a
-- technical tolerance for the time between the application's database clock read and the INSERT inside one request, not a rule value.
-- Locks: CREATE FUNCTION and CREATE TRIGGER (a short SHARE ROW EXCLUSIVE lock on each table; no rewrite, no scan).

CREATE FUNCTION app.tg_signed_at_database_clock() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.signed_at IS NULL OR abs(extract(epoch FROM (NEW.signed_at - clock_timestamp()))) > 120 THEN
    RAISE EXCEPTION '%.% %: signed_at must be the database clock of the signing (K740)', TG_TABLE_SCHEMA, TG_TABLE_NAME, NEW.id
      USING ERRCODE = 'check_violation';
  END IF;
  RETURN NEW;
END $$;

CREATE TRIGGER tg_b_signature_signed_at BEFORE INSERT ON app.signature FOR EACH ROW EXECUTE FUNCTION app.tg_signed_at_database_clock();
CREATE TRIGGER tg_b_record_signature_signed_at BEFORE INSERT ON app.record_signature FOR EACH ROW EXECUTE FUNCTION app.tg_signed_at_database_clock();
