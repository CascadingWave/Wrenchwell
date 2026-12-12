-- M256 (Run 14 round R7, the recompute request of an accepted imported history row; REF-69; ruling F1472 RS calculation integrity and roles;
-- Addendum RR11, RR26, RC16). Additive and relaxing only: M001-M130 and M200-M255 are not edited.
-- F1472: the person's accept is the recorded decision only; the accepting person never runs a calculation. The acceptance queues ONE
-- app.calc_recompute_request (PEN-09) naming its source (source_kind imported_history_row, source_id the row) instead of a trigger run, and
-- the existing CalcRecomputeWorker (system job) stores the run of the imported addition (input imported true) and recomputes every later run
-- of the series in occurred-at order, as for a late entry.
-- 1. trigger_run_id DROP NOT NULL (RELAXING, disclosed): a request has a trigger run or a source, never neither
--    (ck_calc_recompute_request_trigger_or_source); every existing row has its trigger run.
-- 2. source_kind (text, the one value imported_history_row) and source_id (uuid), written at insert and never changed
--    (tg_immutable_recompute_source, WW003); one request per source (ux_calc_recompute_request_source).
-- Locks: calc_recompute_request is an operational queue (small); the NOT NULL drop and the new nullable columns rewrite nothing.

ALTER TABLE app.calc_recompute_request ALTER COLUMN trigger_run_id DROP NOT NULL;
ALTER TABLE app.calc_recompute_request ADD COLUMN source_kind text CHECK (source_kind IS NULL OR source_kind IN ('imported_history_row'));
ALTER TABLE app.calc_recompute_request ADD COLUMN source_id uuid;
ALTER TABLE app.calc_recompute_request ADD CONSTRAINT ck_calc_recompute_request_trigger_or_source CHECK (
  trigger_run_id IS NOT NULL OR (source_kind IS NOT NULL AND source_id IS NOT NULL));
ALTER TABLE app.calc_recompute_request ADD CONSTRAINT ck_calc_recompute_request_source_pair CHECK ((source_kind IS NULL) = (source_id IS NULL));
CREATE UNIQUE INDEX ux_calc_recompute_request_source ON app.calc_recompute_request (org_id, source_id) WHERE source_id IS NOT NULL;
CREATE TRIGGER tg_immutable_recompute_source BEFORE UPDATE ON app.calc_recompute_request FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('source_kind', 'source_id');
