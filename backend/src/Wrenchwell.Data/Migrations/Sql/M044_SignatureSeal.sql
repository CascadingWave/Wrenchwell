-- M044 (Run 3 Gate 4: CSE-7, fix contract F149; Functional Spec Closeout v1 section 3 "A write against a sealed record fails
-- in the database even if the service were bypassed"). Additive only; M001-M043 are not edited. No new table, no trigger change.
-- 1. app.tg_signature_frozen (CREATE OR REPLACE of the M038 function; the trigger tg_signature_frozen BEFORE UPDATE on
--    app.signature is unchanged): a signature whose parent work order is Closed is sealed with it. ANY UPDATE of such a
--    signature, the SG2 supersede included, is refused (WW001). Until now the seal on app.signature fired on INSERT only
--    (tg_work_order_child_sealed, M038), so a Closed order's completer or verifier signature could be marked superseded
--    without a reopen.
--    The parent is resolved the way every seal trigger resolves it: app.signature.work_order_id (NOT NULL, keyed to
--    app.work_order, immutable by tg_immutable_keys), the order every subject type belongs to (work_order, where it equals
--    subject_id; work_order_step; inspection_record; work_order_closeout; work_order_approval; work_order_addendum). No
--    subject type names a request or anything that is not a work order (signature_subject_type_check, M042), so no
--    signature falls outside the seal. The parent row is read FOR SHARE, as tg_work_order_child_sealed reads it, so a close
--    or reopen committing at the same moment is serialized with the supersede. Only status 'closed' seals; a Cancelled order
--    is not sealed by the database (as for every other child).
--    Everything else is exactly M038, checked first and in the same order with the same messages: a superseded signature
--    never changes (WW001); the content never changes, only state, superseded_at, superseded_by_event_id,
--    supersede_reason, row_version, updated_at and updated_by (WW001). The seal is checked last, so every refusal M038 gave
--    keeps its message; the new refusal is the one M038 allowed (SG2 or a version bump on a Closed order).
--    Unchanged and still working:
--    a. the reopen (SL5, WO15; M042 write order): (1) UPDATE work_order to in_progress, then (2) the round, then (3) the
--       round's signatures superseded; at (3) the parent is In progress, so the supersede passes. Superseding before (1)
--       is now refused for the signature as it already was for the round;
--    b. the V4 return and the V6 new round supersede signatures of an order that is not Closed (unchanged);
--    c. M042 exception d: INSERT of the signature an addendum of a Closed order names (the INSERT seal,
--       tg_work_order_child_sealed); this function fires on UPDATE only.

-- ---------------------------------------------------------------- 1. the signature is sealed with its order (F149)
CREATE OR REPLACE FUNCTION app.tg_signature_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep text[] := ARRAY['state','superseded_at','superseded_by_event_id','supersede_reason','row_version','updated_at','updated_by'];
  parent_status text;
BEGIN
  IF OLD.state = 'superseded' THEN
    RAISE EXCEPTION 'signature % is superseded and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
    RAISE EXCEPTION 'signature % cannot change (a signature is never altered; supersede it)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  SELECT w.status INTO parent_status FROM app.work_order w WHERE w.org_id = OLD.org_id AND w.id = OLD.work_order_id FOR SHARE;
  IF parent_status = 'closed' THEN
    RAISE EXCEPTION 'work order % is closed; its signatures cannot change (reopen it first, or record an addendum)', OLD.work_order_id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
