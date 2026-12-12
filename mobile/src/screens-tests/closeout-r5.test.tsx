// Run 8 R5a MOB-24-R8 / K8-67(1) (QA Engineer, tests first, RED): NO INVENTED TEXT on a regulated record. The usual
// result is the server's nothing_found meaning; "what was done" is asked for ONLY where the server's closeout rules
// require it (closeoutRules.whatWasDoneRequired - CloseoutService: every level but routine) and sent as typed; where it
// is not required the body carries no whatWasDone at all. Today the screen sends template.defaultWork or the invented
// 'Routine work completed' either way. Pins: r5Contract S3. The world is filled by the REAL download apply.
//
// CONFLICT SURFACED (not edited): closeout-threetap.test.tsx AC1 still pins body.whatWasDone = the template's
// 'Routine PM done' on a routine order; under K8-67(1) that pin is the invented text this suite forbids. The
// Orchestrator/Developer rules which stands; QA did not modify the passing test.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { createWorldAsync, queuedAsync, type World } from './r3bWorld';
import { WoId, load, serverWorkOrderRow } from '../testing/r5Contract';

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

const closeout = () => load<{ default: ComponentType }>('../app/wo/[id]/closeout', 'MOB-24-R8 / K8-67').default;
const Invented = ['Routine work completed', 'Routine PM done', 'No defect found'];

async function worldWithRulesAsync(whatWasDoneRequired: boolean): Promise<World> {
  const w = await createWorldAsync([]);
  // DISCLOSED EDIT, W5b QA (K8-99 (1), K8-100): the default fixture's three REQUIRED steps had no result - an order with
  // open required steps, on which the mockup's blocked state (scr-mob-closeout s2) now HIDES the quick closeout. The
  // fixture's steps are now the same three steps with the server's recorded result 'passed' (all entered), so this suite
  // keeps proving K8-67(1) on an order the quick closeout is legitimately offered for. No assertion changed.
  const row = serverWorkOrderRow({
    detail: {
      closeoutRules: { failureCodeRequired: false, selfCertReason: false, whatWasDoneRequired },
      steps: [
        { id: 'st-1', title: 'Lock out pump 2', required: true, safety: false, stepType: 'check', rowVersion: 1, result: 'passed' },
        { id: 'st-2', title: 'Check bearing temperature', required: true, safety: false, stepType: 'number', rowVersion: 1, result: 'passed' },
        { id: 'st-3', title: 'Supervisor sign-off', required: true, safety: false, stepType: 'signature', rowVersion: 2, result: 'passed' },
      ] as never,
    },
  });
  // a stray template field from an older seed must not leak into the body either
  (row as unknown as { template: unknown }).template = { defaultFinding: 'No defect found', defaultWork: 'Routine PM done' };
  await applyChanges(w.store, 'work_order', [row]);
  return w;
}

async function openUsualAsync(): Promise<ReturnType<typeof userEvent.setup>> {
  const C = closeout();
  await act(async () => { render(<C />); });
  const user = userEvent.setup();
  await user.press(await screen.findByText('Use usual result'));
  return user;
}

describe('K8-67(1): what was done is asked for only where required, and never invented', () => {
  test('NOT required: the closeout body is nothing_found with NO whatWasDone member, and no invented text anywhere', async () => {
    mockWorld = await worldWithRulesAsync(false);
    const user = await openUsualAsync();
    expect(screen.queryByTestId('ww-what-was-done')).toBeNull(); // nothing extra to type on a routine order
    await user.press(screen.getByText('Send'));

    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    const body = ops[0].body as Record<string, unknown>;
    expect(body.finding).toBe('nothing_found');
    expect(body).not.toHaveProperty('whatWasDone'); // RED today: 'Routine PM done' / 'Routine work completed' is sent
    const text = JSON.stringify(body);
    for (const phrase of Invented) expect(text).not.toContain(phrase);
  });

  test('REQUIRED: a "what was done" box appears BEFORE Send and its typed text is the body.whatWasDone', async () => {
    mockWorld = await worldWithRulesAsync(true);
    const user = await openUsualAsync();
    const box = await screen.findByTestId('ww-what-was-done'); // RED today: no such input
    await user.type(box, 'Replaced bearing, ran 10 min, temperature normal');
    await user.press(screen.getByText('Send'));

    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    const body = ops[0].body as Record<string, unknown>;
    expect(body.finding).toBe('nothing_found');
    expect(body.whatWasDone).toBe('Replaced bearing, ran 10 min, temperature normal');
    for (const phrase of Invented) expect(JSON.stringify(body)).not.toContain(phrase);
  });

  test('REQUIRED but left blank (whitespace): Send queues NOTHING - no default fills the gap (negative)', async () => {
    mockWorld = await worldWithRulesAsync(true);
    const user = await openUsualAsync();
    await user.type(await screen.findByTestId('ww-what-was-done'), '   ');
    const send = screen.queryByText('Send'); // a hidden or a refusing Send both pass; a queued op never does
    if (send !== null) await user.press(send);
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
    expect(screen.queryByText(/Saved on this device/)).toBeNull();
  });
});
