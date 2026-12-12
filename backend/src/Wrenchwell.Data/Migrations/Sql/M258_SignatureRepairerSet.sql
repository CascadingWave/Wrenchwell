-- M258 (Run 13b round R2, the repairer exclusion set of a signature slot; HCF-24). Relaxing only: M001-M130 and M200-M257 are not edited.
-- No new table, no data change.
-- app.signature_slot_rule signature_slot_rule_excluded_sets_check (latest M123) gains repairer: the signer of a slot may be required to
-- differ from the person who did the repair. The list is restated in full with every earlier value kept (the M123 swap pattern), NOT VALID
-- and then validated.
-- Re-runnable: the CHECK is dropped IF EXISTS before it is added.
-- Locks: the CHECK swap takes a short ACCESS EXCLUSIVE lock on app.signature_slot_rule (a small table of pack data); the validation is a
-- scan without rewrite under SHARE UPDATE EXCLUSIVE.

ALTER TABLE app.signature_slot_rule DROP CONSTRAINT IF EXISTS signature_slot_rule_excluded_sets_check;
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT signature_slot_rule_excluded_sets_check CHECK (
  excluded_sets <@ ARRAY['performer','earlier_signer','procedure_user','record_creator','repairer']::text[]) NOT VALID;
ALTER TABLE app.signature_slot_rule VALIDATE CONSTRAINT signature_slot_rule_excluded_sets_check;
