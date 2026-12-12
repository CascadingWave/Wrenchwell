// Run 8 R2 MOB-06-AC1 (Developer-authored at round time): offline, my day renders the DOWNLOADED horizon with its
// "as of" time and the real waiting count from the queue - never a silent empty success; with nothing downloaded the
// honest unavailable state stands (the QA my-day suite pins that half).
import { render, screen } from '@testing-library/react-native';

jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn() } }));

const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({ get: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => true,
}));

const mockList = jest.fn();
const mockAll = jest.fn();
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => ({
    store: { list: (...a: unknown[]) => mockList(...a) },
    queue: { all: (...a: unknown[]) => mockAll(...a) },
  }),
}));

import MyDay from '../app/my-day';

describe('my day offline fallback (MOB-06-AC1)', () => {
  beforeEach(() => {
    mockGet.mockReset();
    mockList.mockReset();
    mockAll.mockReset();
  });

  test('offline with a downloaded horizon: the cached orders render with the as-of time and the waiting count', async () => {
    mockGet.mockResolvedValue({ kind: 'network', error: 'offline' });
    mockList.mockResolvedValue([
      { collection: 'work_order', id: 'w1', value: { number: 'WO-001284', title: 'Pump inspection', status: 'in_progress' }, updatedAt: '2026-11-12T07:12:00Z' },
      { collection: 'work_order', id: 'w2', value: { number: 'WO-001285', title: 'Belt check', status: 'approved', dueLocalDate: '2026-11-18' }, updatedAt: '2026-11-12T07:10:00Z' },
    ]);
    mockAll.mockResolvedValue([{ opId: 'a', state: 'queued' }, { opId: 'b', state: 'applied' }, { opId: 'c', state: 'conflict' }]);
    await render(<MyDay />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy();
    expect(screen.getByText(/WO-001285/)).toBeTruthy();
    expect(screen.getByText(/as of .*07:12.*downloaded/)).toBeTruthy();
    // the state line counts queued + conflict, never the applied one, and says the saved-on-device wording
    expect(screen.getByText('No connection: 2 saved on this device')).toBeTruthy();
    expect(screen.queryByText(/unavailable right now/)).toBeNull();
  });

  test('offline with NOTHING downloaded: the honest unavailable state stands (no invented rows)', async () => {
    mockGet.mockResolvedValue({ kind: 'network', error: 'offline' });
    mockList.mockResolvedValue([]);
    mockAll.mockResolvedValue([]);
    await render(<MyDay />);
    expect(await screen.findByText(/unavailable right now/)).toBeTruthy();
    expect(screen.getByText(/nothing is downloaded yet/)).toBeTruthy();
  });
});
