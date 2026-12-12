// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): MOB-10-AC1 "... after sync the record shows the Late flag and
// reason" (audit item 16: "the late flag and reason are dropped on the device", wo/[id].tsx TimeEntryMeta). The SERVER feed
// already carries them (MobileFeedAssembler SyncTimeEntry(..., Late, LateReason)), the REAL download apply stores them, and
// the work order screen renders each time entry through RecordTimes - but with no Late flag and no reason.
// The op body half of MOB-10-AC1 (the user's reason rides POST /time) is already pinned by r5b-time.test.tsx and is walked
// LIVE in e2e-mobile/w5b-late-report.spec.ts (W5b-5b: the server's own record holds late + the reason).
// Contract: under each late entry the screen shows a flag reading "Late" and the reason as entered (a not-late entry shows
// neither). The exact layout is the Developer's (no mockup shows a late time entry on the detail); the words are the AC's.
import { render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { serverWorkOrderRow } from '../testing/r5Contract';
import { load, withDetailExtras, type ServerTimeEntry } from '../testing/r5bContract';
import { createWorldAsync, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ id: '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d' }), // = r5Contract WoId (a jest.mock factory may not reference imports)
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const detail = () => load<{ default: ComponentType }>('../app/wo/[id]', 'MOB-10-AC1').default;

const LateReason = 'Written up after the dead zone at the river pumps';
const Late: ServerTimeEntry = {
  id: 'te-late', occurredAt: '2026-11-12T16:15:00.000Z', recordedAt: '2026-11-12T22:40:00.000Z', enteredBy: 'Tess Technician',
  hours: 1, late: true, lateReason: LateReason,
};
const OnTime: ServerTimeEntry = {
  id: 'te-ontime', occurredAt: '2026-11-12T14:05:00.000Z', recordedAt: '2026-11-12T14:06:00.000Z', enteredBy: 'Sam Supervisor',
  hours: 0.5, late: false, lateReason: null,
};

describe('W5b-J2 MOB-10-AC1: after sync the work order shows the Late flag and the reason', () => {
  test('a late server time entry (late: true, lateReason) shows "Late" and its reason; the on-time entry shows neither', async () => {
    mockWorld = await createWorldAsync([]);
    // the REAL download apply of the server's row (the feed shape SyncTimeEntry: late + lateReason)
    const row = withDetailExtras(serverWorkOrderRow({ status: 'in_progress' }), { timeEntries: [Late, OnTime], siteTimeZone: 'America/Chicago' });
    await applyChanges(mockWorld.store, 'work_order', [row]);
    const stored = (await mockWorld.store.get('work_order', row.id))?.value as { timeEntries?: { late?: unknown; lateReason?: unknown }[] };
    expect(stored.timeEntries?.[0]?.late).toBe(true); // precondition: the download keeps the server\'s late flag
    expect(stored.timeEntries?.[0]?.lateReason).toBe(LateReason);

    const D = detail();
    await render(<D />);
    expect(await screen.findByText('Occurred 10:15 as entered by Tess Technician')).toBeTruthy(); // precondition: the time entries render (MOB-10-AC4)
    expect(screen.getAllByText(/^Late\b/)).toHaveLength(1); // the late entry is flagged "Late" on the record (MOB-10-AC1)
    expect(screen.getByText(new RegExp(LateReason))).toBeTruthy(); // the reason entered is shown with it
  });
});
