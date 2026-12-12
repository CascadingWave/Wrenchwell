-- M252 (Run 14 round R7, the durable pack-provisioned flag of a qualification requirement; FX14-5 (K12, F505); the entry's PROPOSED M281
-- built as the next free number of this builder's range, Addendum RC16). Additive only: M001-M130 and M200-M251 are not edited. No new table.
-- app.qualification_requirement.pack_provisioned boolean NOT NULL DEFAULT false: true for a row the pack provisioner
-- (PackQualificationRequirementProvisioner) inserted. The F505 rule (a pack requirement blocks only when it is checked at signing alone)
-- reads this flag instead of looking up the identity.qualificationrequirement.provisioned audit row on the hot path.
-- Backfill (data, idempotent): true for every row that has a provisioned audit event of the same organization (the evidence the service
-- read until now). Customer-created rows stay false.
-- tg_immutable_pack_provisioned (conservative; RS identity): the flag is immutable once written (platform.tg_immutable, WW003), created
-- AFTER the backfill: a row is pack-provisioned or not from its insert; neither an administrator nor a later content version can clear or set it.
-- The repair of stored F505-violating rows (block with a check point other than signing) is the QualificationRequirementRepair job, which
-- writes one qualification.requirement.repaired audit row per row it changes; this migration changes no enforcement.
-- Locks: ADD COLUMN with a constant default (catalog only, no rewrite); the backfill UPDATE touches the provisioned rows of a small table;
-- CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock.

ALTER TABLE app.qualification_requirement ADD COLUMN pack_provisioned boolean NOT NULL DEFAULT false;

UPDATE app.qualification_requirement r SET pack_provisioned = true
WHERE NOT r.pack_provisioned AND EXISTS (
  SELECT 1 FROM audit.audit_event a
  WHERE a.org_id = r.org_id AND a.entity_id = r.id AND a.action = 'identity.qualificationrequirement.provisioned');

CREATE TRIGGER tg_immutable_pack_provisioned BEFORE UPDATE ON app.qualification_requirement
  FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('pack_provisioned');
