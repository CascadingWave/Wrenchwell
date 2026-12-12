// Run 8 R3a MOB-17 (R8-37): on-device validation of readings and quantities. Values are stored AS TYPED with their
// unit and never auto-converted; a decrease on a cumulative meter is a CONFIRMATION with the last value, never a
// silent accept or a silent refusal. The server re-validates at apply either way (the device check is the kind one).
// W6-G (K8-112): the feed sends a meter with no plausible range as min/max null (SyncMeter Min/Max decimal?) - null is NO
// bound (a meter without a range accepts every number), never "Expected null to null"
export type MeterDef = { unit: string; min?: number | string | null; max?: number | string | null; decimals?: number | null; lastValue?: number | string | null; cumulative?: boolean };

/** W6-G (MOB-17-AC2): a number as a person reads it - thousands grouped by a space ("18 450", "1 000 000.5"). */
export function groupedNumber(value: number): string {
  const [whole, fraction] = String(Math.abs(value)).split('.');
  const grouped = whole.length > 4 ? whole.replace(/\B(?=(\d{3})+(?!\d))/g, ' ') : whole;
  return `${value < 0 ? '-' : ''}${grouped}${fraction !== undefined ? `.${fraction}` : ''}`;
}

function bound(n: number | string | null | undefined): number | undefined {
  const v = typeof n === 'string' && n.trim().length > 0 ? Number(n) : n;
  return typeof v === 'number' && Number.isFinite(v) ? v : undefined;
}

export function validateReading(value: number, meter: MeterDef):
  { ok: true } | { error: string } | { confirm: 'decrease'; message: string } {
  if (!Number.isFinite(value)) return { error: 'Enter a number.' };
  // review fix (verify_779a03b #6): a one-sided bound is honoured; the range message states whichever bounds exist
  const min = bound(meter.min);
  const max = bound(meter.max);
  if ((min !== undefined && value < min) || (max !== undefined && value > max)) {
    const lo = min !== undefined ? String(min) : '-';
    const hi = max !== undefined ? String(max) : '-';
    return { error: `Expected ${lo} to ${hi} ${meter.unit}` };
  }

  const decimals = bound(meter.decimals);
  if (decimals !== undefined && countDecimals(value) > decimals) {
    return { error: `Use at most ${decimals} decimal place${decimals === 1 ? '' : 's'} for ${meter.unit}.` };
  }

  const last = bound(meter.lastValue);
  if (meter.cumulative === true && last !== undefined && value < last) {
    return { confirm: 'decrease', message: `Lower than the last reading (${groupedNumber(last)} ${unitShort(meter.unit)}). Confirm and say why.` };
  }

  return { ok: true };
}

export function validateQuantity(value: number, o: { wholeOnly: boolean }): { ok: true } | { error: string } {
  if (!Number.isFinite(value) || value <= 0) return { error: 'Enter a quantity above zero.' };
  if (o.wholeOnly && !Number.isInteger(value)) return { error: 'This unit takes whole numbers only.' };
  return { ok: true };
}

/** W6-G (MOB-17-AC2 "18 450 h"): the hours unit reads as "h" in the decrease prompt; every other unit as it is labelled. */
function unitShort(unit: string): string {
  return /^(hours?|hrs?|h)$/i.test(unit.trim()) ? 'h' : unit;
}

function countDecimals(value: number): number {
  // review fix (verify_779a03b #5): String(1e-7) is "1e-7" - count decimals from the exponent form too, never 0
  if (!Number.isFinite(value)) return 0;
  const text = Math.abs(value).toString();
  const sci = /^(\d+)(?:\.(\d+))?e([+-]\d+)$/i.exec(text);
  if (sci !== null) {
    const fractionLen = (sci[2] ?? '').length;
    const exp = Number(sci[3]);
    return Math.max(0, fractionLen - exp);
  }

  const dot = text.indexOf('.');
  return dot === -1 ? 0 : text.length - dot - 1;
}
