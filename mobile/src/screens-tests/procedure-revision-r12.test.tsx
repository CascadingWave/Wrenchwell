// Run 12 R1e (S28, SAF-22; Builder B4): the native procedure view on the downloaded safety panel. A lockout/tagout item that names a
// procedure carries revisionNo, effectiveDate, newerRevisionApproved and syncedAt in the change feed (detail.safety.items); the checklist
// shows the revision, the effective date, the last sync time and the newer-revision warning, acknowledged or not. An item without the
// fields (a hazard, a plain lockout text) shows no procedure line. The world is filled by the REAL download apply (r5Contract).
import { act, render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { procedureLines, syncedText } from '../domain/procedures';
import { createWorldAsync, type World } from './r3bWorld';
import { load, serverWorkOrderRow, type SafetyPanel } from '../testing/r5Contract';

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
  useLocalSearchParams: () => ({ id: '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d' }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: jest.fn(), post: jest.fn(), send: jest.fn() }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const checklist = () => load<{ default: ComponentType }>('../app/wo/[id]/checklist', 'R12 R1e S28').default;
const SYNCED = '2026-11-12T15:05:00.000Z';
const Loto = { id: 'sf-9', kind: 'loto', text: 'LOTO-PRESS-3', required: true, documentId: 'd1', revisionNo: 2, effectiveDate: '2026-11-10', syncedAt: SYNCED };

async function renderWith(safety: { acknowledged: boolean; items: unknown[] }): Promise<void> {
  mockWorld = await createWorldAsync([]);
  await applyChanges(mockWorld.store, 'work_order', [serverWorkOrderRow({ detail: { safety: safety as SafetyPanel } })]);
  const C = checklist();
  await act(async () => { render(<C />); });
  await screen.findByText('Lock out pump 2');
}

describe('R1e S28: procedure revision on the downloaded lockout item', () => {
  test('revision, effective date and last sync time show on an acknowledged panel; no warning while no newer revision', async () => {
    await renderWith({ acknowledged: true, items: [{ ...Loto, newerRevisionApproved: false }] });
    expect(screen.getByTestId('ww-procedure-revision')).toBeTruthy();
    expect(screen.getByText('Revision 2, effective 2026-11-10')).toBeTruthy();
    expect(screen.getByText(`Last synced ${syncedText(SYNCED)}`)).toBeTruthy();
    expect(screen.queryByTestId('ww-procedure-newer')).toBeNull();
  });

  test('a newer approved revision shows the warning as an alert', async () => {
    await renderWith({ acknowledged: true, items: [{ ...Loto, newerRevisionApproved: true }] });
    expect(screen.getByTestId('ww-procedure-newer').props.accessibilityRole).toBe('alert');
    expect(screen.getByText(/A newer revision has been approved since this one/)).toBeTruthy();
  });

  test('items without the procedure fields show no procedure line (negative)', async () => {
    await renderWith({ acknowledged: false, items: [{ id: 'sf-1', kind: 'hazard', text: 'Pinch point', required: true }, { id: 'sf-2', kind: 'loto', text: 'Lock out at MCC-4', required: true }] });
    expect(screen.queryByTestId('ww-procedure-revision')).toBeNull();
    expect(screen.getByText('Pinch point')).toBeTruthy(); // the unacknowledged panel is unchanged
  });
});

describe('R1e S28: procedureLines', () => {
  test('a revision without an effective date reads not approved yet; a missing sync time is left out', () => {
    expect(procedureLines({ id: 'x', kind: 'loto', text: 'LOTO-1', revisionNo: 1 })).toEqual({ title: 'LOTO-1', revision: 'Revision 1, not approved yet', synced: null, newer: null });
  });

  test('a non-lockout item or one without a revision number is not a procedure', () => {
    expect(procedureLines({ id: 'x', kind: 'hazard', text: 'Hot', revisionNo: 1 })).toBeNull();
    expect(procedureLines({ id: 'x', kind: 'loto', text: 'LOTO-1' })).toBeNull();
  });

  test('syncedText keeps a value that is not a date', () => {
    expect(syncedText('not-a-date')).toBe('not-a-date');
  });
});
