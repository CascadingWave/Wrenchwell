-- M006 hand-written controls (PDM sections 7 and 8, table notes).
-- retain_until is never shortened; the stamp subject never changes
CREATE FUNCTION rules.tg_retention_stamp_monotonic() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.retain_until < OLD.retain_until THEN
    RAISE EXCEPTION 'retain_until cannot be shortened (% -> %)', OLD.retain_until, NEW.retain_until USING ERRCODE = 'WW002';
  END IF;
  IF NEW.record_type_id IS DISTINCT FROM OLD.record_type_id OR NEW.record_id IS DISTINCT FROM OLD.record_id THEN
    RAISE EXCEPTION 'retention stamp subject is immutable' USING ERRCODE = 'WW003';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_retention_stamp_monotonic BEFORE UPDATE ON rules.retention_stamp
  FOR EACH ROW EXECUTE FUNCTION rules.tg_retention_stamp_monotonic();

-- a purge policy cannot be approved for a type that is not purge-supported
CREATE FUNCTION rules.tg_purge_policy_supported() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status = 'approved' AND NOT EXISTS (SELECT 1 FROM rules.record_type r WHERE r.id = NEW.record_type_id AND r.purge_supported) THEN
    RAISE EXCEPTION 'record type is not purge-supported; the policy cannot be approved' USING ERRCODE = 'WW002';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_purge_policy_supported BEFORE INSERT OR UPDATE ON rules.purge_policy
  FOR EACH ROW EXECUTE FUNCTION rules.tg_purge_policy_supported();

-- approved rule sets are immutable except approved -> superseded and effective_to
CREATE FUNCTION rules.tg_rule_set_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status IN ('approved', 'superseded') THEN
    IF NOT (
      (NEW.status = OLD.status OR (OLD.status = 'approved' AND NEW.status = 'superseded'))
      AND NEW.name = OLD.name AND NEW.version = OLD.version AND NEW.effective_from = OLD.effective_from
      AND NEW.source_citation IS NOT DISTINCT FROM OLD.source_citation
      AND NEW.owner_pack_id IS NOT DISTINCT FROM OLD.owner_pack_id
      AND NEW.approved_by IS NOT DISTINCT FROM OLD.approved_by
      AND NEW.approved_at IS NOT DISTINCT FROM OLD.approved_at) THEN
      RAISE EXCEPTION 'approved rule set % v% is immutable; create a new version', OLD.name, OLD.version USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_rule_set_freeze BEFORE UPDATE ON rules.rule_set
  FOR EACH ROW EXECUTE FUNCTION rules.tg_rule_set_freeze();

-- rule_value: org_id copied from its rule set
CREATE FUNCTION rules.ctrg_rule_value_org_matches_set() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM rules.rule_set s WHERE s.id = NEW.rule_set_id AND s.org_id IS NOT DISTINCT FROM NEW.org_id) THEN
    RAISE EXCEPTION 'rule value org_id must equal its rule set org_id' USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_rule_value_org_matches_set AFTER INSERT OR UPDATE ON rules.rule_value
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rules.ctrg_rule_value_org_matches_set();

-- effective ranges for one (rule_set_id, rule_key) do not overlap (no btree_gist, so a trigger)
CREATE FUNCTION rules.ctrg_rule_value_no_overlap() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF EXISTS (SELECT 1 FROM rules.rule_value v WHERE v.rule_set_id = NEW.rule_set_id AND v.rule_key = NEW.rule_key AND v.id <> NEW.id
      AND daterange(v.effective_from, v.effective_to, '[)') && daterange(NEW.effective_from, NEW.effective_to, '[)')) THEN
    RAISE EXCEPTION 'rule value % overlaps an existing range for key %', NEW.id, NEW.rule_key USING ERRCODE = '23P01';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_rule_value_no_overlap AFTER INSERT OR UPDATE ON rules.rule_value
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION rules.ctrg_rule_value_no_overlap();
