-- M284 (Run 16 round R1, INV-14 FIFO costing as an organization setting; Functional Spec R1 sections 3.2, 3.5 and 10; Addendum RE1-RE4,
-- RE8: the next free number after M283; ruling F1801: no stored layer counters, the valuation view computes them from the layer rows).
-- Additive only: M001-M283 are not edited; no table is created, no data is changed, no trigger is replaced.
-- app.part_cost gains the FIFO bookkeeping of the part, written only by the ledger post under the part_cost row lock (StockLedger, FOR UPDATE):
--   fifo_cutover_id: the cut-over (app.costing_cutover) this part's open layers belong to; null until the part's first posting after a switch
--     to FIFO (lazy opening, RE2). Its FK is added by M285 once app.costing_cutover exists.
--   next_layer_seq: the FIFO sequence number the next layer of the part takes (then incremented under the lock); starts at 1.
--   uncovered_qty: quantity issued under a negative stock override that no layer covered (RE3); the next receipt covers it first; never < 0.
--   last_layer_unit_cost_usd: the unit cost of the most recently consumed or created layer (the cost of an uncovered shortfall, RE3).
--   average_unit_cost_usd and last_receipt_unit_cost_usd keep their meaning and stay maintained under both methods (RE2, RE4).
-- app.stock_transaction gains costing_method: the method the row was costed under ('average' or 'fifo'); new rows only, old rows stay null
--   (read as average). The ledger stays append-only: tg_reject_update, tg_reject_delete, tg_reject_truncate, tg_a_stock_transaction_check
--   (bin, reversal, return) and tg_stock_balance_apply are untouched; ADD COLUMN fires none of them. part_cost keeps tg_bump_row_version,
--   tg_immutable_keys (part_id, created_at, created_by), tg_reject_delete and tg_reject_truncate unchanged.
-- Applied once through the EF migration history; a second bootstrap finds M284 in the history and runs nothing.
-- Locks: ADD COLUMN with a constant default or no default does not rewrite either table (ACCESS EXCLUSIVE for an instant). The part_cost
-- CHECKs are checked on the existing rows (one row per part, small). The stock_transaction CHECK is added NOT VALID and validated in a second
-- statement (SHARE UPDATE EXCLUSIVE: posts continue while the all-null column is scanned).

ALTER TABLE app.part_cost ADD COLUMN fifo_cutover_id uuid;
ALTER TABLE app.part_cost ADD COLUMN next_layer_seq bigint DEFAULT 1 CHECK (next_layer_seq >= 1) NOT NULL;
ALTER TABLE app.part_cost ADD COLUMN uncovered_qty numeric(18,4) DEFAULT 0 CHECK (uncovered_qty >= 0) NOT NULL;
ALTER TABLE app.part_cost ADD COLUMN last_layer_unit_cost_usd numeric(14,4) CHECK (last_layer_unit_cost_usd IS NULL OR last_layer_unit_cost_usd >= 0);

ALTER TABLE app.stock_transaction ADD COLUMN costing_method text;
ALTER TABLE app.stock_transaction ADD CONSTRAINT ck_stock_transaction_costing_method CHECK (costing_method IS NULL OR costing_method IN ('average','fifo')) NOT VALID;
ALTER TABLE app.stock_transaction VALIDATE CONSTRAINT ck_stock_transaction_costing_method;
