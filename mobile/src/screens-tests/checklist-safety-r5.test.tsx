// Run 8 R5a K8-70 / MOB-05-AC3 on the REAL feed (QA Engineer, tests first, RED): the safety acknowledgement is ORDER
// level. ChecklistStepTypes has no safety type, so every downloaded step has safety false (K8-68 #1); the checklist
// therefore shows the downloaded safety PANEL (detail.safety {acknowledged, items}) as ONE acknowledgement at the top
// when it has items and is not acknowledged, and Acknowledge queues the existing safety_ack op (POST
// /work-orders/{id}/safety-ack). An empty or an already-acknowledged panel offers nothing. The world is filled by the
// REAL download apply (r5Contract S1/S2).
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { createWorldAsync, queuedAsync, type World } from './r3bWorld';
import { WoId, load, serverWorkOrderRow, type SafetyPanel } from '../testing/r5Contract';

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
  useLocalSearchParams: () => ({ id: '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d' }), // = WoId, inlined: a jest.mock factory may not reference imports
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

const checklist = () => load<{ default: ComponentType }>('../app/wo/[id]/checklist', 'K8-70 / MOB-05-AC3').default;
const Items: SafetyPanel['items'] = [
  { id: 'sf-1', kind: 'lockout', text: 'Lock out and tag out pump 2 at MCC-4', required: true },
  { id: 'sf-2', kind: 'ppe', text: 'Face shield and gloves', required: true },
];

async function renderWith(safety: SafetyPanel): Promise<void> {
  mockWorld = await createWorldAsync([]);
  await applyChanges(mockWorld.store, 'work_order', [serverWorkOrderRow({ detail: { safety } })]);
  const C = checklist();
  await act(async () => { render(<C />); });
  await screen.findByText('Lock out pump 2'); // the steps rendered (all safety false on the real feed)
}

describe('K8-70: the order-level safety panel is ONE acknowledgement at the top of the checklist', () => {
  test('items + not acknowledged: the item texts show ABOVE the steps with one Acknowledge, which queues safety_ack', async () => {
    await renderWith({ acknowledged: false, items: Items });
    expect(screen.getByText(Items[0].text)).toBeTruthy(); // RED today: the panel is never read
    expect(screen.getByText(Items[1].text)).toBeTruthy();
    expect(screen.getAllByText('Acknowledge')).toHaveLength(1); // ONE acknowledgement, offered without opening a step
    const tree = JSON.stringify(screen.toJSON());
    expect(tree.indexOf(Items[0].text)).toBeLessThan(tree.indexOf('Lock out pump 2')); // at the top

    const user = userEvent.setup();
    await user.press(screen.getByText('Acknowledge'));
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('safety_ack');
    expect(ops[0].method).toBe('POST');
    expect(ops[0].path).toBe(`/api/v1/work-orders/${WoId}/safety-ack`);
    expect((ops[0].body as { occurredAt?: string }).occurredAt).toBeTruthy();
    for (const it of Items) expect(JSON.stringify(ops[0].body)).not.toContain(it.text); // no item text in the body
  });

  test('an EMPTY panel offers nothing - no acknowledgement, no invented text (negative)', async () => {
    await renderWith({ acknowledged: false, items: [] });
    expect(screen.queryByText('Acknowledge')).toBeNull();
    expect(screen.queryByText(/lock out and tag out|face shield/i)).toBeNull();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('an ALREADY-acknowledged panel offers no second acknowledgement', async () => {
    await renderWith({ acknowledged: true, items: Items });
    expect(screen.queryByText('Acknowledge')).toBeNull();
  });
});
