-- M292 (Run 16 review fix round, finding OR2: calculation integrity; INV-14c; Functional Spec R1 sections 3.6 and 4.8; ruling F1801: computed
-- from the layer rows, no stored counters). Additive only: M001-M291 are not edited (M288 stays frozen); the view app.part_valuation is replaced
-- in place (CREATE OR REPLACE VIEW with the same column names, types and order), no table, no grant change, no data change.
-- Why: M288 set valuation_unit_cost_usd = round(open value / open_priced_qty, 4), the priced open quantity only. Every caller (inv.stock_value,
--   RW-PT-01 stock_value) multiplies that unit cost by the FULL on-hand quantity, so an unpriced open layer was valued at the priced layers'
--   cost and the stock value was overstated (5 at 2.00 plus 5 unpriced: 20.00 shown, 10.00 true).
-- New rule for valuation_unit_cost_usd:
--   fifo_active (as M288: the organization's latest cut-over is fifo AND part_cost.fifo_cutover_id is that cut-over) and open_qty > 0:
--     round(exact open priced value / open_qty, 4), the divisor is the WHOLE open quantity: an unpriced open layer counts in the quantity and
--     carries no value, so on hand x unit cost equals the priced open value (5 at 2.00 plus 5 unpriced: 1.0000, 10.00; 3 at 2.00 left plus
--     5 unpriced: 0.7500, 6.00). When no open layer is priced the exact value is null and so is the unit cost: the part is unpriced (the KPI
--     and the reports leave it out and count it), never 0 and never the average.
--   open_qty = 0 or not fifo_active: average_unit_cost_usd, as M288 (under the average method identical to today's figure).
-- Every other column is M288's unchanged: method, average_unit_cost_usd, open_qty, open_priced_qty, open_value_usd (rounded to 4 places for
-- display; the unit cost divides the exact value), next_issue_unit_cost_usd.
-- security_invoker stays true (the FORCE RLS of app.part_cost, app.costing_cutover and app.part_cost_layer applies to the caller, so a caller
-- sees only its own organization's parts). No SECURITY DEFINER function; ww_app holds SELECT only (REVOKE and GRANT restated, idempotent).
-- Applied once through the EF migration history; a second bootstrap finds M292 in the history and runs nothing.
-- Locks: CREATE OR REPLACE VIEW takes ACCESS EXCLUSIVE on the view only for an instant; no lock on the base tables beyond the catalog entries.

CREATE OR REPLACE VIEW app.part_valuation WITH (security_invoker = true) AS
SELECT pc.org_id,
       pc.part_id,
       COALESCE(lc.method, 'average') AS method,
       pc.average_unit_cost_usd,
       COALESCE(ol.open_qty, 0)::numeric(18,4) AS open_qty,
       COALESCE(ol.open_priced_qty, 0)::numeric(18,4) AS open_priced_qty,
       round(COALESCE(ol.open_value_usd, 0), 4) AS open_value_usd,
       hl.unit_cost_usd AS next_issue_unit_cost_usd,
       CASE WHEN ol.open_qty > 0 THEN round(ol.open_value_usd / ol.open_qty, 4)
            ELSE pc.average_unit_cost_usd END AS valuation_unit_cost_usd
FROM app.part_cost pc
LEFT JOIN LATERAL (
  SELECT c.id, c.method FROM app.costing_cutover c
  WHERE c.org_id = pc.org_id
  ORDER BY c.effective_at DESC, c.id DESC
  LIMIT 1) lc ON true
LEFT JOIN LATERAL (
  SELECT sum(y.remaining_qty) AS open_qty,
         sum(y.remaining_qty) FILTER (WHERE y.unit_cost_usd IS NOT NULL) AS open_priced_qty,
         sum(y.remaining_qty * y.unit_cost_usd) FILTER (WHERE y.unit_cost_usd IS NOT NULL) AS open_value_usd
  FROM app.part_cost_layer y
  WHERE lc.method = 'fifo' AND pc.fifo_cutover_id = lc.id
    AND y.org_id = pc.org_id AND y.part_id = pc.part_id AND y.cutover_id = lc.id AND y.state = 'open') ol ON true
LEFT JOIN LATERAL (
  SELECT y.unit_cost_usd FROM app.part_cost_layer y
  WHERE lc.method = 'fifo' AND pc.fifo_cutover_id = lc.id
    AND y.org_id = pc.org_id AND y.part_id = pc.part_id AND y.cutover_id = lc.id AND y.state = 'open'
  ORDER BY y.layer_seq
  LIMIT 1) hl ON true;
REVOKE ALL ON app.part_valuation FROM PUBLIC;
GRANT SELECT ON app.part_valuation TO ww_app;
