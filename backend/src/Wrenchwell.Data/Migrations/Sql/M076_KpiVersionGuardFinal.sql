-- M076 (Run 7 round R2, CO-R7-13 / CSE-R6-27: an approved KPI definition version is final; Fix of CSE-R6-27).
-- Additive only: M001-M075 are not edited (M069 is read, never changed). Data-free: nothing is deleted and no row is rewritten.
-- app.tg_kpi_version_guard is replaced with CREATE OR REPLACE FUNCTION: the M069 body unchanged except that the
-- 'approved > approved' branch (move_cols := ARRAY['effective_to']) is removed. An approved row updated with the same status
-- now falls into the existing OLD.status = NEW.status branch (no movable column), so moving its effective_to without
-- superseding it is refused with WW001 ck_kpi_version_final: a window is closed only by the replace path.
-- Unchanged: the insert rule (ck_kpi_version_insert); the superseded freeze; the set-once rule
-- (ck_kpi_version_effective_to_once); draft > approved (approval names its approver); draft > superseded (discarded or
-- rejected); approved > superseded (replaced, with effective_to in the same update, as KpiLibraryService.ApproveAsync does).
-- No product path updates an approved version without superseding it (KpiLibraryService sets EffectiveTo only together with
-- Status = superseded), so no other transition is kept.
-- Same name, signature, LANGUAGE plpgsql, SECURITY INVOKER and no search_path setting, as M069 defined it (the M074/M075
-- trigger-function replacement idiom); the trigger tg_kpi_version_guard itself is not recreated. The sibling
-- app.tg_kpi_target_guard (a target is closed by setting effective_to once) is by design and NOT touched.
-- Locks: CREATE OR REPLACE FUNCTION takes no table lock.

CREATE OR REPLACE FUNCTION app.tg_kpi_version_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  base_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  move_cols text[];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NOT (NEW.status = 'draft' OR (NEW.status = 'approved' AND NEW.version_no = 1)) THEN
      RAISE EXCEPTION 'KPI version %: a new version is saved as a draft', NEW.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_insert';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.status = 'superseded' THEN
    IF (to_jsonb(NEW) - base_cols) IS DISTINCT FROM (to_jsonb(OLD) - base_cols) THEN
      RAISE EXCEPTION 'KPI version % is superseded and never changes', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_final';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.effective_to IS NOT NULL AND NEW.effective_to IS DISTINCT FROM OLD.effective_to THEN
    RAISE EXCEPTION 'KPI version %: effective_to is set once', OLD.version_no
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_effective_to_once';
  END IF;
  IF OLD.status = 'draft' AND NEW.status = 'approved' THEN
    IF NEW.approved_by IS NULL OR NEW.approved_at IS NULL THEN
      RAISE EXCEPTION 'KPI version %: an approval names its approver', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
    END IF;
    move_cols := ARRAY['status','approved_by','approved_at'];
  ELSIF OLD.status = 'draft' AND NEW.status = 'superseded' THEN
    IF NEW.superseded_reason NOT IN ('discarded','rejected') THEN
      RAISE EXCEPTION 'KPI version %: a draft is discarded or rejected, never replaced', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
    END IF;
    move_cols := ARRAY['status','superseded_at','superseded_reason','superseded_note'];
  ELSIF OLD.status = 'approved' AND NEW.status = 'superseded' THEN
    IF NEW.superseded_reason <> 'replaced' THEN
      RAISE EXCEPTION 'KPI version %: an approved version is only replaced', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
    END IF;
    move_cols := ARRAY['status','superseded_at','superseded_reason','superseded_note','superseded_by_version_id','effective_to'];
  ELSIF OLD.status = NEW.status THEN
    move_cols := ARRAY[]::text[];
  ELSE
    RAISE EXCEPTION 'KPI version %: % to % is not allowed', OLD.version_no, OLD.status, NEW.status
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
  END IF;
  IF (to_jsonb(NEW) - (base_cols || move_cols)) IS DISTINCT FROM (to_jsonb(OLD) - (base_cols || move_cols)) THEN
    RAISE EXCEPTION 'KPI version %: only the status move may change this version', OLD.version_no
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_final';
  END IF;
  RETURN NEW;
END $$;
