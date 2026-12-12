// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107) MR8-11-AC5 "a device error is reported and counted": the device report
// SENDS storeDamaged: true. JEST-ONLY because the web target could not keep a damaged store across a re-open: the live
// attempt (e2e-mobile/w6e2-damaged.spec.ts E2-17, log dev_scratch/w6e2/w6e2-damaged-run1.log) damaged the partition's
// integrity probe, re-opened the app and signed in again, and the new web install opened a working store (My day
// loaded) - a new install does not reopen the damaged partition. The server counting the flag is proven by backend
// integration (W5aServerTests MR811_AC5). No production code is changed here.
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'iPhone 15', osVersion: '18.1', deviceName: 'Tess phone' }));

type Call = { method: string; path: string; body?: Record<string, unknown> };
const mockCalls: Call[] = [];
jest.mock('../../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../../auth/session'),
  deviceRowIdAsync: async () => 'dev-row-42',
  client: () => ({
    put: async (path: string, body?: Record<string, unknown>) => { mockCalls.push({ method: 'PUT', path, body }); return { kind: 'ok', status: 204, body: undefined, replayed: false }; },
  }),
}));

import { reportDeviceAsync, reportStoreDamagedAsync } from '../report';

beforeEach(() => { mockCalls.length = 0; });

test('MR8-11-AC5: the damaged-store report PUTs storeDamaged: true with the unsynced count unknown (null)', async () => {
  await reportStoreDamagedAsync();
  expect(mockCalls).toHaveLength(1);
  expect(mockCalls[0].path).toBe('/api/v1/mobile/devices/dev-row-42');
  expect(mockCalls[0].body?.['storeDamaged']).toBe(true);
  expect(mockCalls[0].body?.['unsyncedCount']).toBeNull();
});

test('MR8-11-AC5: once answered, the next ordinary report does not repeat the flag (one damage = one count)', async () => {
  await reportStoreDamagedAsync();
  await reportDeviceAsync({ unsyncedCount: 0 });
  expect(mockCalls).toHaveLength(2);
  expect(mockCalls[1].body?.['storeDamaged']).toBeUndefined();
});
