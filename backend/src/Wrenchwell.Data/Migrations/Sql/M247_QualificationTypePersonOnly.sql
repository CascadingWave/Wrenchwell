-- M247 (Run 14 round R6, person-only qualification types; Functional Spec Refrigerant R6 sections 1.1 item 3, 2.1 (M271), 2.4 and 4.1;
-- REF-59; Addendum RR23, RC16; open question Q-R6-5). The spec's proposed number M271 is taken as M247 (RC16). Additive only: M001-M130
-- and M200-M246 are not edited. No new table, no data change.
-- app.qualification_type.person_only boolean NOT NULL DEFAULT false: add, update, suspend, reinstate and revoke of a qualification of such a
-- type are a person's act only (RegulatedActorGuard in the service; rule, import, sync, API key and AI refused 403
-- regulated_action_person_only). Every existing type keeps false (the as-built behaviour). The pack provisioner sets it from the pack's
-- qualification_type data (the five refrigerant types ship person_only true).
-- tg_qualification_type_person_only_kept (BEFORE UPDATE OF person_only, conservative; RS identity): once true the flag is never set back
-- to false (a later content version or an administrator cannot silently relax the person-only rule; WW001). A disclosed fork: the spec
-- does not say whether the flag may be cleared.
-- Locks: ADD COLUMN with a constant default (catalog only, no rewrite); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock on a small
-- table.

ALTER TABLE app.qualification_type ADD COLUMN person_only boolean DEFAULT false NOT NULL;

CREATE FUNCTION app.tg_qualification_type_person_only_kept() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.person_only AND NOT NEW.person_only THEN
    RAISE EXCEPTION 'qualification type % is person-only and stays person-only', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_qualification_type_person_only_kept BEFORE UPDATE OF person_only ON app.qualification_type
  FOR EACH ROW EXECUTE FUNCTION app.tg_qualification_type_person_only_kept();
