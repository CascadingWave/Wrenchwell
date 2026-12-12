// Run 8 R3a MOB-16 / PLT-63 location only on a user action (QA Engineer, tests first, RED until
// src/location/policy exists - the manifest scan below is a SENTINEL and is green by design, so a library can
// never add a background-location permission silently, Priya lens). Contract P10 in src/testing/r3Contract.ts.
// Red reason today: "not implemented: ../policy arrives in R3 (MOB-16)".
import { load, type LocationModule } from '../../testing/r3Contract';

const L = () => load<LocationModule>('../location/policy', 'MOB-16');

const coords = { latitude: 29.95, longitude: -90.07 };

describe('MOB-16-AC1 location only on a user action', () => {
  test('without a user action NOTHING is requested or read - zero location reads over a shift', async () => {
    const request = jest.fn(async () => 'granted' as const);
    const read = jest.fn(async () => coords);
    const r = await L().oneShotLocation({ userAction: false, request, read });
    expect(r.ok).toBe(false);
    expect(request).not.toHaveBeenCalled();
    expect(read).not.toHaveBeenCalled();
  });

  test('on a user action the reading is one-shot: one request, one read', async () => {
    const request = jest.fn(async () => 'granted' as const);
    const read = jest.fn(async () => coords);
    const r = await L().oneShotLocation({ userAction: true, request, read });
    expect(r).toEqual({ ok: true, coords });
    expect(request).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledTimes(1);
  });
});

describe('MOB-16-AC3 denied permission', () => {
  test('a denial answers the exact message and never reads', async () => {
    const read = jest.fn(async () => coords);
    const r = await L().oneShotLocation({ userAction: true, request: async () => 'denied' as const, read });
    expect(r).toEqual({ ok: false, message: 'Location is off. Pick a site from the list' });
    expect(read).not.toHaveBeenCalled();
  });
});

describe('MOB-16-AC2 manifest check (negative, sentinel - green by design)', () => {
  test('app.json declares NO background location permission or background mode anywhere', () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const manifest = JSON.stringify(require('../../../app.json'));
    expect(manifest).not.toContain('ACCESS_BACKGROUND_LOCATION');
    expect(manifest).not.toMatch(/UIBackgroundModes[^\]]*location/i); // background sync modes may exist; location never
    expect(manifest).not.toMatch(/NSLocationAlways/); // "always" location is never asked for
  });
});
