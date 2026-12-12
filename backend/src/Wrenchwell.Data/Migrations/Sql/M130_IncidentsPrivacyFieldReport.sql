-- M130 (Run 12 round R6 part B, Pack A Safety: incidents, incident privacy, the field report; SAF-11, SAF-65, SAF-66, SAF-67; Addendum S21,
-- S22, S25, S33, S42; rulings F530, F538, F907, F908, F921). Additive and relaxing only: M001-M129 and M200-M210 are not edited. No new table,
-- no data change.
-- 1. rules.record_type.audit_reads boolean NOT NULL DEFAULT false (SAF-65 AC3, AC5): a type whose detail reads by anyone but the record's
--    creator are audited (records.packrecord.viewed, via ui | export | packet, in the read's transaction). Registered from the manifest
--    record_types item (audit_reads true on safety_incident) by the shared registration call (SystemSeeder, ww_owner).
-- 2. app.visibility_rule (F907, F538, SAF-65b, SAF-65e):
--    a. role_template_code text NULL (a role template code, ^[a-z][a-z0-9_.]{0,79}$), write-once (tg_immutable_role_template_code): ONE
--       visible_only rule row covers every role instantiated from the template (app.role.template_code), so no per-instance rows.
--    b. owner_visible boolean NOT NULL DEFAULT false: the creator of a record of the type reads, lists and searches their own records although
--       the rule names none of their roles (only on a visible_only record type rule, ck_visibility_rule_owner_visible).
--    c. ck_visibility_rule_shape restated in full: a visible_only record type rule names exactly one of role_id and role_template_code; the
--       hide shapes (record type hidden from a role, K717; field hidden) name no template.
-- 3. app.config_list.code text NULL (F908, S33): the stable code of a list a pack ships (safety_incident_type, safety_incident_severity), set
--    once at the switch-on that creates the list; unique per organization when set (ux_config_list_code). No kind widening: the incident
--    lists use the existing kinds type and category.
-- 4. app.work_request (SAF-67, F530, F921): converted_pack_record_id uuid NULL (the incident a person converted the request to; FK to
--    app.pack_record (org_id, id), indexed, one request per incident); the status converted_to_incident joins the three status CHECKs (the
--    request's own and request_status_history from/to; each list restated in full with the twelve codes); the history transition reuses
--    convert (no widening). ck_work_request_converted_incident: converted_to_incident carries its incident; ck_work_request_converted_once: a
--    request converts to a work order or to an incident, never both. A request converted to an incident is frozen by its own trigger
--    (app.tg_request_incident_freeze: no status change, only the link columns; app.tg_request_snapshot_freeze of M077 is not replaced and keeps
--    guarding the submitted snapshot of every request). The purge guard (M035,
--    rules.tg_guard_retention_delete for work_request) is NOT widened: a request converted to an incident is not purgeable (conservative,
--    the incident is a regulated record and its source request stays).
-- Locks: ADD COLUMN nullable, or with a constant default (catalog only, no rewrite); each new CHECK is added NOT VALID and validated after (a
-- scan without rewrite under SHARE UPDATE EXCLUSIVE); each restated CHECK is a DROP then ADD NOT VALID (a short ACCESS EXCLUSIVE lock on
-- app.visibility_rule, app.work_request and app.request_status_history, small tables), validated after; the two indexes are built over
-- small tables (config lists, requests); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock on app.work_request.

-- ---------------------------------------------------------------- 1. record_type audit_reads
ALTER TABLE rules.record_type ADD COLUMN audit_reads boolean DEFAULT false NOT NULL;

-- ---------------------------------------------------------------- 2. visibility_rule role template and owner visible
ALTER TABLE app.visibility_rule ADD COLUMN role_template_code text;
ALTER TABLE app.visibility_rule ADD COLUMN owner_visible boolean DEFAULT false NOT NULL;
ALTER TABLE app.visibility_rule ADD CONSTRAINT ck_visibility_rule_role_template_code CHECK (
  role_template_code IS NULL OR role_template_code ~ '^[a-z][a-z0-9_.]{0,79}$') NOT VALID;
ALTER TABLE app.visibility_rule VALIDATE CONSTRAINT ck_visibility_rule_role_template_code;
ALTER TABLE app.visibility_rule DROP CONSTRAINT ck_visibility_rule_shape;
ALTER TABLE app.visibility_rule ADD CONSTRAINT ck_visibility_rule_shape CHECK (
  (subject_kind = 'record_type' AND effect = 'visible_only' AND field_code IS NULL AND num_nonnulls(role_id, role_template_code) = 1)
  OR (subject_kind = 'record_type' AND effect = 'hide' AND field_code IS NULL AND role_id IS NOT NULL AND role_template_code IS NULL)
  OR (subject_kind = 'field' AND effect = 'hide' AND field_code IS NOT NULL AND role_template_code IS NULL)) NOT VALID;
ALTER TABLE app.visibility_rule VALIDATE CONSTRAINT ck_visibility_rule_shape;
ALTER TABLE app.visibility_rule ADD CONSTRAINT ck_visibility_rule_owner_visible CHECK (
  NOT owner_visible OR (subject_kind = 'record_type' AND effect = 'visible_only')) NOT VALID;
ALTER TABLE app.visibility_rule VALIDATE CONSTRAINT ck_visibility_rule_owner_visible;
CREATE TRIGGER tg_immutable_role_template_code BEFORE UPDATE ON app.visibility_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('role_template_code');
CREATE INDEX ix_visibility_rule_role_template_code ON app.visibility_rule (org_id, role_template_code) WHERE role_template_code IS NOT NULL;

-- ---------------------------------------------------------------- 3. config_list code
ALTER TABLE app.config_list ADD COLUMN code text;
ALTER TABLE app.config_list ADD CONSTRAINT ck_config_list_code CHECK (code IS NULL OR code ~ '^[a-z][a-z0-9_]{0,79}$') NOT VALID;
ALTER TABLE app.config_list VALIDATE CONSTRAINT ck_config_list_code;
CREATE UNIQUE INDEX ux_config_list_code ON app.config_list (org_id, code) WHERE code IS NOT NULL;
CREATE TRIGGER tg_immutable_code BEFORE UPDATE ON app.config_list FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('code');

-- ---------------------------------------------------------------- 4. work_request converted to an incident
ALTER TABLE app.work_request ADD COLUMN converted_pack_record_id uuid;
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_converted_pack_record_id FOREIGN KEY (org_id, converted_pack_record_id)
  REFERENCES app.pack_record (org_id, id) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT fk_work_request_converted_pack_record_id;
CREATE UNIQUE INDEX ux_work_request_converted_pack_record_id ON app.work_request (org_id, converted_pack_record_id) WHERE converted_pack_record_id IS NOT NULL;

ALTER TABLE app.work_request DROP CONSTRAINT work_request_status_check;
ALTER TABLE app.work_request ADD CONSTRAINT work_request_status_check CHECK (
  status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn',
             'converted_to_incident')) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT work_request_status_check;
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_converted_incident CHECK (status <> 'converted_to_incident' OR converted_pack_record_id IS NOT NULL) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT ck_work_request_converted_incident;
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_converted_once CHECK (converted_work_order_id IS NULL OR converted_pack_record_id IS NULL) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT ck_work_request_converted_once;

ALTER TABLE app.request_status_history DROP CONSTRAINT request_status_history_from_status_check;
ALTER TABLE app.request_status_history ADD CONSTRAINT request_status_history_from_status_check CHECK (
  from_status IS NULL OR from_status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam',
                                         'withdrawn','converted_to_incident')) NOT VALID;
ALTER TABLE app.request_status_history VALIDATE CONSTRAINT request_status_history_from_status_check;
ALTER TABLE app.request_status_history DROP CONSTRAINT request_status_history_to_status_check;
ALTER TABLE app.request_status_history ADD CONSTRAINT request_status_history_to_status_check CHECK (
  to_status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn',
                'converted_to_incident')) NOT VALID;
ALTER TABLE app.request_status_history VALIDATE CONSTRAINT request_status_history_to_status_check;

-- a request converted to an incident is frozen like a terminal request (its own trigger; app.tg_request_snapshot_freeze of M077 is kept as it
-- is, and still guards the submitted snapshot for every status): it never changes status again and only its link columns may change
CREATE FUNCTION app.tg_request_incident_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  link_cols text[] := ARRAY['duplicate_of_request_id','duplicate_of_work_order_id','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status = 'converted_to_incident' THEN
    IF NEW.status IS DISTINCT FROM OLD.status THEN
      RAISE EXCEPTION 'request % is % and cannot move to %', OLD.reference_code, OLD.status, NEW.status USING ERRCODE = 'WW001';
    END IF;
    IF (to_jsonb(NEW) - link_cols) IS DISTINCT FROM (to_jsonb(OLD) - link_cols) THEN
      RAISE EXCEPTION 'request % is %; only its link columns may change', OLD.reference_code, OLD.status USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_request_incident_freeze BEFORE UPDATE ON app.work_request FOR EACH ROW EXECUTE FUNCTION app.tg_request_incident_freeze();
