-- M246 (Run 14 round R6, technician certification: the suspended status; Functional Spec Refrigerant R6 sections 1.1 item 1, 2.1 (M270),
-- 2.5 and 4.1; REF-59; Addendum RR23, RC16). The spec's proposed number M270 is taken as M246 (RC16: the next free number after M245).
-- Relaxing plus one additive guard: M001-M130 and M200-M245 are not edited. No new table, no data change.
-- 1. Disclosed relaxation (the M216 / M239 pattern: DROP, ADD NOT VALID, VALIDATE under the same name): qualification_status_check (the
--    implicit column CHECK of M004, name read from the catalog) gains 'suspended'. Every existing row keeps its status (valid, expired,
--    revoked); the only new admission is a suspended row, written by the suspend service as a person's audited act (F1398, F1402).
--    ix_qualification_expiry (M004, WHERE status = 'valid') is unchanged: a suspended qualification is not held (QualificationStatus.Holds,
--    spec 2.5), so the expiry reminder does not run for it.
-- 2. tg_qualification_status_transition (BEFORE UPDATE OF status, additive, conservative; RS identity): the database backstop of spec 4.1:
--    revoked is terminal (as built: no status change away from revoked), and suspended is entered only from valid and left only to valid
--    (reinstate) or revoked (revoke). Every other transition the services make today (valid to expired, valid to revoked, expired to valid
--    on a renewal) is untouched. Refusal WW001, mapped by the service to 409 qualification_status_conflict.
-- Locks: the CHECK swap takes a short ACCESS EXCLUSIVE lock on app.qualification (DROP then ADD NOT VALID), validated after under SHARE
-- UPDATE EXCLUSIVE (a scan, no rewrite); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock.

-- ---------------------------------------------------------------- 1. status suspended (relaxing, disclosed)
ALTER TABLE app.qualification DROP CONSTRAINT qualification_status_check;
ALTER TABLE app.qualification ADD CONSTRAINT qualification_status_check CHECK (status IN ('valid','expired','revoked','suspended')) NOT VALID;
ALTER TABLE app.qualification VALIDATE CONSTRAINT qualification_status_check;

-- ---------------------------------------------------------------- 2. the transition backstop
CREATE FUNCTION app.tg_qualification_status_transition() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status IS NOT DISTINCT FROM OLD.status THEN
    RETURN NEW;
  END IF;
  IF OLD.status = 'revoked' THEN
    RAISE EXCEPTION 'qualification % is revoked and cannot move to %', OLD.id, NEW.status USING ERRCODE = 'WW001';
  END IF;
  IF NEW.status = 'suspended' AND OLD.status <> 'valid' THEN
    RAISE EXCEPTION 'qualification % is % and cannot be suspended', OLD.id, OLD.status USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status = 'suspended' AND NEW.status NOT IN ('valid','revoked') THEN
    RAISE EXCEPTION 'qualification % is suspended and cannot move to %', OLD.id, NEW.status USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_qualification_status_transition BEFORE UPDATE OF status ON app.qualification
  FOR EACH ROW EXECUTE FUNCTION app.tg_qualification_status_transition();
