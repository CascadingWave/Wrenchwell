/**
 * Run 16 R1 strings (INV-14, INV-14c): costing method on the stock settings card, the costing history, the FIFO tag on ledger rows and the
 * cost layers on the part detail. Lazy: imported only by the lazily loaded parts screens. English only. The product records and calculates;
 * the copy never says "accounting entry" or "revalued".
 */
export const p16 = {
  costing: {
    legend: 'Costing method',
    average: 'Average cost (default)',
    fifo: 'First in, first out (FIFO)',
    note: 'Stock on hand keeps its current average cost when you switch; nothing already posted or closed changes.',
    current: 'Costing method in force: {method}',
    since: 'since {at}',
    pending: 'Proposed costing method: {method}',
    history: 'Costing history',
    historyCaption: 'Costing method changes, newest first',
    historyEmpty: 'The costing method has never been changed. Average cost applies.',
    when: 'When', from: 'From', to: 'To', approvedBy: 'Approved by', reason: 'Reason',
    methods: { average: 'Average cost', fifo: 'FIFO' } as Record<string, string>,
    fifoTag: 'FIFO',
  },
  layers: {
    costing: 'Costing: {method}',
    fifoSince: 'Costing: FIFO since {at}',
    nextUnit: 'Next unit costs {cost}',
    valuation: 'Valuation cost {cost}',
    show: 'Cost layers',
    caption: 'Open cost layers, oldest first (the next issue takes the first row)',
    seq: 'Layer', kind: 'From', received: 'Received', original: 'Original', remaining: 'Remaining', unitCost: 'Unit cost',
    uncovered: 'Issued beyond the layers (covered by the next receipt): {qty}',
    empty: 'No open cost layers. The average cost applies until the next stock movement.',
    loading: 'Loading cost layers...',
    failed: 'The cost layers could not be loaded.',
    kinds: { cutover_opening: 'Stock at the switch', receive: 'Receipt', opening: 'Opening stock', return: 'Return', adjust: 'Adjustment' } as Record<string, string>,
    unpriced: 'Not available',
  },
  errors: {
    costing_method_invalid: 'Choose average cost or FIFO.',
    costs_not_visible: 'Costs are shown only to people who may see work order costs.',
    stock_changed_retry: 'The stock changed while this was posted. Try again.',
  } as Record<string, string>,
};
