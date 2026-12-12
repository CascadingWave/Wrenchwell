// Run 8 R3a MOB-17 on-device unit and range validation (QA Engineer, tests first, RED until src/domain/measure
// exists). Contract P3 in src/testing/r3Contract.ts. R8-37: values are stored as typed with the unit, never
// auto-converted. Red reason today: "not implemented: ../measure arrives in R3 (MOB-17)".
import { load, type MeasureModule } from '../../testing/r3Contract';

const M = () => load<MeasureModule>('../domain/measure', 'MOB-17');

describe('MOB-17-AC1 out of range', () => {
  test('710 on a 0..100 psi meter answers the exact message "Expected 0 to 100 psi"', () => {
    expect(M().validateReading(710, { unit: 'psi', min: 0, max: 100 })).toEqual({ error: 'Expected 0 to 100 psi' });
  });

  test('boundary: the limits themselves are valid, one beyond is not', () => {
    expect(M().validateReading(100, { unit: 'psi', min: 0, max: 100 })).toEqual({ ok: true });
    expect(M().validateReading(0, { unit: 'psi', min: 0, max: 100 })).toEqual({ ok: true });
    expect(M().validateReading(101, { unit: 'psi', min: 0, max: 100 })).toEqual({ error: 'Expected 0 to 100 psi' });
    expect(M().validateReading(-1, { unit: 'psi', min: 0, max: 100 })).toEqual({ error: 'Expected 0 to 100 psi' });
  });

  test('a meter without limits accepts the value', () => {
    expect(M().validateReading(710, { unit: 'psi' })).toEqual({ ok: true });
  });
});

describe('MOB-17-AC2 decrease on a cumulative meter needs a confirmation', () => {
  test('1845 after a last reading of 18450 hours answers confirm decrease naming the last value', () => {
    const r = M().validateReading(1845, { unit: 'h', cumulative: true, lastValue: 18450 });
    expect(r).toMatchObject({ confirm: 'decrease' });
    if (!('confirm' in r)) return;
    expect(r.message).toMatch(/Lower than the last reading/);
    expect(r.message).toMatch(/18[\s  ]?450/); // the last value is in the message (grouping is presentation)
  });

  test('an increase on a cumulative meter needs no confirmation', () => {
    expect(M().validateReading(18460, { unit: 'h', cumulative: true, lastValue: 18450 })).toEqual({ ok: true });
  });

  test('a decrease on a NON-cumulative meter is ordinary (gauges go down)', () => {
    expect(M().validateReading(40, { unit: 'psi', lastValue: 70 })).toEqual({ ok: true });
  });
});

describe('R8-37 values are kept as typed with the unit', () => {
  test('71.5 psi is valid as typed; nothing converts it', () => {
    expect(M().validateReading(71.5, { unit: 'psi' })).toEqual({ ok: true });
  });

  test('more decimals than the meter allows is refused inline', () => {
    expect(M().validateReading(71.55, { unit: 'psi', decimals: 1 })).toMatchObject({ error: expect.any(String) });
    expect(M().validateReading(71.5, { unit: 'psi', decimals: 1 })).toEqual({ ok: true });
  });
});

describe('MOB-17-AC4 quantity (negative)', () => {
  test('-2 is refused for any unit; 1.5 is refused for a whole-numbers-only unit', () => {
    expect(M().validateQuantity(-2, { wholeOnly: true })).toMatchObject({ error: expect.any(String) });
    expect(M().validateQuantity(-2, { wholeOnly: false })).toMatchObject({ error: expect.any(String) });
    expect(M().validateQuantity(1.5, { wholeOnly: true })).toMatchObject({ error: expect.any(String) });
  });

  test('whole positive quantities pass; fractions pass where the unit allows them; zero is refused (a positive number)', () => {
    expect(M().validateQuantity(2, { wholeOnly: true })).toEqual({ ok: true });
    expect(M().validateQuantity(1.5, { wholeOnly: false })).toEqual({ ok: true });
    expect(M().validateQuantity(0, { wholeOnly: true })).toMatchObject({ error: expect.any(String) });
  });
});
