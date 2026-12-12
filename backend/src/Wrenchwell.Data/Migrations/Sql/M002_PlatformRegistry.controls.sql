-- M002 hand-written controls (PDM section 4 attachment rules).
CREATE TRIGGER tg_valid_time_zone BEFORE INSERT OR UPDATE OF default_time_zone ON platform.organization
  FOR EACH ROW EXECUTE FUNCTION platform.tg_valid_time_zone('default_time_zone');
