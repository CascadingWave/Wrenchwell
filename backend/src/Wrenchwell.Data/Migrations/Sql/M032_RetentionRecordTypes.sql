-- M032 (Run 3 round R1b, Retention module; PEN-13 record type registry hook, PEN-16 retention anchors; Addendum D17;
-- Functional Spec Work Orders v1 section 7.12; R1b contract sections 5 and 6).
-- Additive only: one catalog column and two policy columns, each defaulted so every existing row keeps its meaning.
-- No S1 migration is edited, nothing is removed.
--
-- 1. rules.record_type.regulated (PEN-13): a closed record of a regulated type takes addenda only; the sealed-record rule
--    (WOM-30) reads this flag, never the literal type name. Default false: no existing type is regulated. The rows are not
--    written here: types are registered by SystemSeeder.RegisterRecordTypesAsync (system-seed.json record_types, the same
--    shared call a pack uses), which refuses a table that does not exist. work_order is registered there as regulated, with
--    work_order_asset, work_order_status_event and work_order_clock following it on work_order_id.
--    closing_statuses (Addendum D17 b) is not added in this round: the R1b contract builds the flag only; it arrives with
--    the round that evaluates closing statuses.
-- 2. rules.retention_policy.anchor_kind and anchor_event (PEN-16 data shape). own_event (the default, the existing
--    behaviour) is the only kind the engine evaluates: retain_until = the record's trigger event date + period.
--    later_of and linked_record_event are stored but never evaluated; a stamp under them never expires ("eligible:
--    never", fail keep, decision D10a) and the policy screen warns. anchor_event names the event (own_event: optional,
--    the record type's trigger event; the other kinds: required, e.g. 'closed,disposed' or 'asset.disposed').
--    rules.retention_policy stays append-only (tg_reject_update): an anchor change is a new approved version.
ALTER TABLE rules.record_type ADD COLUMN regulated boolean NOT NULL DEFAULT false;

ALTER TABLE rules.retention_policy ADD COLUMN anchor_kind text NOT NULL DEFAULT 'own_event'
  CONSTRAINT ck_retention_policy_anchor_kind CHECK (anchor_kind IN ('own_event','later_of','linked_record_event'));
ALTER TABLE rules.retention_policy ADD COLUMN anchor_event text
  CONSTRAINT ck_retention_policy_anchor_event_length CHECK (anchor_event IS NULL OR char_length(anchor_event) BETWEEN 1 AND 200);
ALTER TABLE rules.retention_policy ADD CONSTRAINT ck_retention_policy_anchor_event_required
  CHECK (anchor_kind = 'own_event' OR anchor_event IS NOT NULL);

