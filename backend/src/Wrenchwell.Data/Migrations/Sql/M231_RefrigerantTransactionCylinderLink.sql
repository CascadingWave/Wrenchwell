-- M231 (Run 14 round R2, the links between transactions and cylinders; Functional Spec Refrigerant R2 sections 2.2, 2.5 and 2.9; REF-15,
-- REF-16; Addendum RR5, RC16). The spec's proposed number M236 is taken as M231 (RC16). Additive only.
-- app.refrigerant_transaction.cylinder_id (M227, plain uuid) gains its FK to app.refrigerant_cylinder (created in M229) and its index; the
-- service validates the cylinder under RLS and the site scope (a foreign or out-of-site id is 404, retired 409, another type 422).
-- app.refrigerant_cylinder_event.recovery_transaction_id (M230) gains its FK to app.refrigerant_transaction and its index.
-- Constraint names follow the house fk_<table>_<column> pattern (the spec's fk_refrigerant_transaction_cylinder is
-- fk_refrigerant_transaction_cylinder_id).
-- Locks: SHARE ROW EXCLUSIVE on app.refrigerant_transaction (created in this run, few rows) and on the new empty event table; the FK on the
-- transaction validates over rows whose cylinder_id is null.

ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_cylinder_id FOREIGN KEY (org_id, cylinder_id) REFERENCES app.refrigerant_cylinder (org_id, id);
-- the cylinder's transactions (the balance sums; also the cylinder key's index)
CREATE INDEX ix_refrigerant_transaction_cylinder_id ON app.refrigerant_transaction (org_id, cylinder_id) WHERE cylinder_id IS NOT NULL;
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_recovery_transaction_id FOREIGN KEY (org_id, recovery_transaction_id) REFERENCES app.refrigerant_transaction (org_id, id);
CREATE INDEX ix_refrigerant_cylinder_event_recovery_transaction_id ON app.refrigerant_cylinder_event (org_id, recovery_transaction_id) WHERE recovery_transaction_id IS NOT NULL;
