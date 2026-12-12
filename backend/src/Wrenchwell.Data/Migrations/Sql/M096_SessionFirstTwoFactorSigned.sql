-- M096 (Run 9 R3-FIX item A; r3fix_items.md). Additive only; no applied migration is edited (M001-M095 frozen).
-- app.session.first_two_factor_signed_at: stamped once by the first signing of the session given with the credential and the second factor
-- (auth method credential_and_second_factor). The relaxed step-up of a record type (K523, "first in session two components, later the
-- password again") reads this column, so a credential-free Simple signing or a password-only signing never stands in for the first
-- two-component ceremony. first_signed_at (M095) keeps its meaning: any first signing of the session (the offline gate, PEN-22).
-- Set once (WW001), as first_signed_at.
-- Locks: ALTER TABLE ADD COLUMN without a default (catalog-only, no rewrite); CREATE TRIGGER takes a brief SHARE ROW EXCLUSIVE lock on app.session.
ALTER TABLE app.session ADD COLUMN first_two_factor_signed_at timestamptz;
CREATE FUNCTION app.tg_session_first_two_factor_signed_once() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.first_two_factor_signed_at IS NOT NULL AND NEW.first_two_factor_signed_at IS DISTINCT FROM OLD.first_two_factor_signed_at THEN
    RAISE EXCEPTION 'session %: the first two-component signing time is set once', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_session_first_two_factor_signed_once';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_session_first_two_factor_signed_once BEFORE UPDATE ON app.session FOR EACH ROW EXECUTE FUNCTION app.tg_session_first_two_factor_signed_once();
