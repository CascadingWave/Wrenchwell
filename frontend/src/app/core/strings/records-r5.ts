/**
 * Run 13 R5 strings (FX13-4 AC6 and AC9, FLT-55). Imported only by lazy feature screens (records, automation), never by the app shell, so the
 * initial bundle does not grow.
 */
export const r5 = {
  /** FX13-4-AC9: a holder of retention.acknowledge_floor on some sites only (the acknowledgment needs the right at every site). */
  ackFloorHint: 'You can acknowledge a lower period only when you hold this right at every site.',
  /** FX13-4-AC6 (F1112): the export list is cut at the server's cap. */
  exportsCut: 'List cut at {n} rows; narrow the filter',
  /** FLT-55: what a rule may and may not do (regulated records take people only). */
  rulesHelp: 'Rules may notify and create work orders; they never sign, certify, lift a hold or move a date.',
};
