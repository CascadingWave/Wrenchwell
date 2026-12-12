-- M250 (Run 14 round R6, the any-of requirement group; Functional Spec Refrigerant R6 sections 1.1 item 7, 5 (QualificationGate.MergeAsync)
-- and 8 (qualification_requirements any_of_group); REF-61, REF-62; Addendum RR23, RC16). Not in spec 2.1 or 2.4 (a disclosed spec-accuracy
-- addition: spec 2.4 says "nothing else" on existing tables, but pack requirement rows are provisioned into app.qualification_requirement
-- (PackQualificationRequirementProvisioner) and the gate merges ROWS, so the group must be stored on the row; dev_status R6 migration row
-- "any-of group"). Additive only: M001-M130 and M200-M249 are not edited. No new table, no data change (every existing row gets null, an
-- ungrouped requirement, the as-built behaviour).
-- app.qualification_requirement.any_of_group text NULL: rows of the same subject (subject_kind with subject_id or subject_code, and
-- slot_code) and the same group code collapse to one OR requirement (satisfied when any member type is held on the date, spec 5).
-- ck_qualification_requirement_any_of_group: a lower-case code of 1 to 100 characters (letters, digits, underscore, dot; for example
-- ref_any_certification or ref_pressure_<class>.any). The group is immutable once written (tg_immutable_any_of_group, platform.tg_immutable,
-- WW003): regrouping would change what an earlier assignment check meant; a different grouping is a new requirement row (retire and add).
-- ix_qualification_requirement_any_of_group (org_id, any_of_group) WHERE any_of_group IS NOT NULL AND retired_at IS NULL: the open members
-- of a group (the merge and the content check).
-- Locks: ADD COLUMN nullable, no default (catalog only); the CHECK added NOT VALID then validated (a scan without rewrite under SHARE UPDATE
-- EXCLUSIVE); the partial index is empty at build; CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock.

ALTER TABLE app.qualification_requirement ADD COLUMN any_of_group text;
ALTER TABLE app.qualification_requirement ADD CONSTRAINT ck_qualification_requirement_any_of_group CHECK (
  any_of_group IS NULL OR any_of_group ~ '^[a-z][a-z0-9_.]{0,99}$') NOT VALID;
ALTER TABLE app.qualification_requirement VALIDATE CONSTRAINT ck_qualification_requirement_any_of_group;
CREATE INDEX ix_qualification_requirement_any_of_group ON app.qualification_requirement (org_id, any_of_group)
  WHERE any_of_group IS NOT NULL AND retired_at IS NULL;
CREATE TRIGGER tg_immutable_any_of_group BEFORE UPDATE ON app.qualification_requirement
  FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('any_of_group');
