-- M288 (Run 16 round R1, INV-14c; Functional Spec R1 sections 3.6, 4.8 and 10; Addendum RE1, RE2, RE8; ruling F1801: computed from the layer
-- rows, no stored counters). Additive only: M001-M287 are not edited; one new view, no table, no data change.
-- app.part_valuation (security_invoker: the FORCE RLS of app.part_cost, app.costing_cutover and app.part_cost_layer applies to the caller, so a
-- caller sees only its own organization's parts): one row per app.part_cost row, the one place reports read a valuation cost.
--   method: the method of the organization's latest cut-over (effective_at DESC, id DESC), else 'average'.
--   fifo_active (internal): method is fifo AND part_cost.fifo_cutover_id is that latest cut-over (the part has been opened under it). A part
--     not yet posted after the switch has no layers of the cut-over and is valued at the average, which equals its lazy opening layer (RE2).
--   open_qty, open_priced_qty: the remaining quantity of the part's open layers of that cut-over (all, priced only); 0 when not fifo_active.
--   open_value_usd: sum(remaining_qty x unit_cost_usd) over the priced open layers, rounded to 4 places for display; 0 when not fifo_active.
--   next_issue_unit_cost_usd: the unit cost of the open layer with the lowest layer_seq (the next unit issued); null when not fifo_active, when
--     there is no open layer, or when that layer is unpriced.
--   valuation_unit_cost_usd: round(exact open value / open_priced_qty, 4) when fifo_active and open_priced_qty > 0; else
--     average_unit_cost_usd (under the average method identical to today's figure).
-- No SECURITY DEFINER function; ww_app holds SELECT only.
-- Applied once through the EF migration history; a second bootstrap finds M288 in the history and runs nothing.
-- Locks: CREATE VIEW takes no lock on the base tables beyond the catalog entries.

CREATE VIEW app.part_valuation WITH (security_invoker = true) AS
SELECT pc.org_id,
       pc.part_id,
       COALESCE(lc.method, 'average') AS method,
       pc.average_unit_cost_usd,
       COALESCE(ol.open_qty, 0)::numeric(18,4) AS open_qty,
       COALESCE(ol.open_priced_qty, 0)::numeric(18,4) AS open_priced_qty,
       round(COALESCE(ol.open_value_usd, 0), 4) AS open_value_usd,
       hl.unit_cost_usd AS next_issue_unit_cost_usd,
       CASE WHEN ol.open_priced_qty > 0 THEN round(ol.open_value_usd / ol.open_priced_qty, 4)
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
