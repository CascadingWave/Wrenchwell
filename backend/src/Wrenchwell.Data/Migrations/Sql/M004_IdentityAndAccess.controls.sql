-- M004 hand-written controls: site scope consistency (PDM app.site_scope note).
-- applies_to_all = true implies no site_scope_site rows; false implies at least one.
CREATE FUNCTION app.ctrg_site_scope_consistent() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE s app.site_scope%ROWTYPE; n int; o uuid; sid uuid;
BEGIN
  IF TG_TABLE_NAME = 'site_scope' THEN
    o := NEW.org_id; sid := NEW.id;
  ELSIF TG_OP = 'DELETE' THEN
    o := OLD.org_id; sid := OLD.site_scope_id;
  ELSE
    o := NEW.org_id; sid := NEW.site_scope_id;
  END IF;
  SELECT * INTO s FROM app.site_scope WHERE org_id = o AND id = sid;
  IF NOT FOUND THEN RETURN NULL; END IF;
  SELECT count(*) INTO n FROM app.site_scope_site WHERE org_id = s.org_id AND site_scope_id = s.id;
  IF s.applies_to_all AND n > 0 THEN
    RAISE EXCEPTION 'site scope % applies to all sites and must list none', s.id USING ERRCODE = '23514';
  ELSIF NOT s.applies_to_all AND n = 0 THEN
    RAISE EXCEPTION 'site scope % must list at least one site', s.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_site_scope_consistent AFTER INSERT OR UPDATE ON app.site_scope
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_site_scope_consistent();
CREATE CONSTRAINT TRIGGER ctrg_site_scope_site_consistent AFTER INSERT OR UPDATE OR DELETE ON app.site_scope_site
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_site_scope_consistent();
