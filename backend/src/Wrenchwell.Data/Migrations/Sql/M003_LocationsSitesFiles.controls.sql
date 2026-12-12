-- M003 hand-written controls: site/root FK (PDM app.site note), hierarchy guards H2 and H7, time zone validity.
ALTER TABLE app.site ADD CONSTRAINT fk_site_id FOREIGN KEY (org_id, id) REFERENCES app.location_node (org_id, id);

CREATE TRIGGER tg_valid_time_zone BEFORE INSERT OR UPDATE OF time_zone ON app.site
  FOR EACH ROW EXECUTE FUNCTION platform.tg_valid_time_zone('time_zone');

-- H2: is_root agrees with the node type's is_root_type
CREATE FUNCTION app.ctrg_location_node_root_type() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM app.location_node_type t WHERE t.org_id = NEW.org_id AND t.id = NEW.node_type_id AND t.is_root_type = NEW.is_root) THEN
    RAISE EXCEPTION 'location node %: is_root must equal the node type is_root_type', NEW.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_location_node_root_type AFTER INSERT OR UPDATE OF node_type_id, is_root ON app.location_node
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_location_node_root_type();

-- a site profile belongs to a root node
CREATE FUNCTION app.ctrg_site_is_root() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM app.location_node n WHERE n.org_id = NEW.org_id AND n.id = NEW.id AND n.is_root) THEN
    RAISE EXCEPTION 'site % is not a root location node', NEW.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_site_is_root AFTER INSERT OR UPDATE ON app.site
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_site_is_root();

-- H7: adjacency and closure agree at commit
CREATE FUNCTION app.ctrg_location_closure_matches_parent() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE expected int; actual int; total int;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM app.location_closure c WHERE c.org_id = NEW.org_id AND c.ancestor_id = NEW.id AND c.descendant_id = NEW.id AND c.depth = 0) THEN
    RAISE EXCEPTION 'location node % has no closure self row', NEW.id USING ERRCODE = '23514';
  END IF;
  SELECT count(*) INTO total FROM app.location_closure c WHERE c.org_id = NEW.org_id AND c.descendant_id = NEW.id AND c.depth > 0;
  IF NEW.parent_id IS NOT NULL THEN
    SELECT count(*) INTO expected FROM app.location_closure c WHERE c.org_id = NEW.org_id AND c.descendant_id = NEW.parent_id;
    SELECT count(*) INTO actual FROM app.location_closure c WHERE c.org_id = NEW.org_id AND c.descendant_id = NEW.id AND c.depth > 0
      AND EXISTS (SELECT 1 FROM app.location_closure p WHERE p.org_id = NEW.org_id AND p.descendant_id = NEW.parent_id
                  AND p.ancestor_id = c.ancestor_id AND p.depth = c.depth - 1);
    IF expected <> actual OR actual <> total THEN
      RAISE EXCEPTION 'location node % ancestor set does not equal its parent ancestors plus parent', NEW.id USING ERRCODE = '23514';
    END IF;
  ELSIF total > 0 THEN
    RAISE EXCEPTION 'root location node % has ancestors in closure', NEW.id USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_location_closure_matches_parent AFTER INSERT OR UPDATE OF parent_id ON app.location_node
  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.ctrg_location_closure_matches_parent();
