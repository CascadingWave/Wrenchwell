// DISCLOSED EDIT, W5 close-out QA: the draft label follows K8-99 (2) ("Saved as Draft XXXX") - see the note at the assertion.
// Run 8 R3b MR8-19 (QA Engineer, tests first, RED): the create-request screen. Asset resolves from the LOCAL code
// index only (P2 createCodeIndex/resolveOffline REAL over store 'asset' records); the saved draft wears the P7
// draftLabel; the safety flag shows the EXACT MR8-19-AC2 wording and queues kind request_safety (drains first,
// R8-30 - the drain order itself is the R3a P7 module's green); "Work order" is offered only when the cached
// permission set (P12 pin: lookup/auth_me) allows. Pins: r3Contract P2, P7, P11, P12.
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the request body was pinned without
// siteId, so every offline request - the safety concern first in line included - was a 422 at sync. CreateRequest
// requires siteId AND locationId and takes the asset as its Guid (assetId), never a code. The seeded asset record now
// carries its siteId and locationId (r3Contract P7R seed pin) and the op body is pinned to {id, siteId, locationId,
// assetId, description, safetyConcern} (proven accepted by backend Run8/R3ContractTests). Intent unchanged.
// NOT changed here: the third test ("Work order" offered only when permitted, P12) keeps its original assertions.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, asset, lookup, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockParams: Record<string, string> = {};
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockGet = jest.fn(async (..._a: unknown[]) => ({ kind: 'network' as const, error: 'offline' }));
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: (...a: unknown[]) => mockGet(...a), post: (...a: unknown[]) => mockGet(...a), send: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const requestNew = () => load<{ default: ComponentType }>('../app/request-new', 'MR8-19').default;

const permissionsWithCreate = lookup('auth_me', { permissions: ['requests.create', 'work_orders.create'] });
const permissionsRequestOnly = lookup('auth_me', { permissions: ['requests.create'] });
const conveyor = asset('a-91', 'AST-000091', 'Conveyor 3', { siteId: 'site-1', locationId: 'loc-9' });

describe('MR8-19 create request offline', () => {
  test('a typed asset code resolves from the LOCAL index; an unknown code offers "Pick from list" and typed entry (AC4)', async () => {
    mockWorld = await createWorldAsync([conveyor, permissionsRequestOnly]);
    const R = requestNew();
    await render(<R />);
    const user = userEvent.setup();
    const field = await screen.findByTestId('ww-request-asset');
    await user.type(field, 'AST-000091');
    // resolved offline: the asset name renders, nothing was fetched
    expect(await screen.findByText(/Conveyor 3/)).toBeTruthy();
    expect(mockGet).not.toHaveBeenCalled();

    await user.clear(field);
    await user.type(field, 'AST-999999');
    expect(await screen.findByText(/Pick from list/)).toBeTruthy();
  });

  test('a saved draft wears the P7 draft label and queues a real request op; the safety flag shows the EXACT wording and the request_safety kind (AC2)', async () => {
    mockWorld = await createWorldAsync([conveyor, permissionsRequestOnly]);
    const R = requestNew();
    await render(<R />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-request-asset'), 'AST-000091');
    await user.type(screen.getByTestId('ww-request-description'), 'Chain dry and noisy');
    await user.press(screen.getByTestId('ww-request-safety')); // the safety concern flag
    await user.press(screen.getByText('Save'));

    // WIRING: ONE real op, safety kind so the drain picks it first (R8-30; order proven at the P7 module layer)
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('request_safety');
    expect(ops[0].path).toBe('/api/v1/requests');
    const body = ops[0].body as { id?: string; description?: string; safetyConcern?: boolean; siteId?: string; locationId?: string; assetId?: string };
    expect(body.safetyConcern).toBe(true);
    expect(body.description).toBe('Chain dry and noisy');
    expect(body.id).toBeTruthy(); // the client UUIDv7 id a replay resolves to one record by
    // contract correction, R3 review: the server's required site AND location, and the asset as its Guid (the
    // downloaded record's id), all taken from the resolved asset record - never the typed code. locationId is
    // required by RequestService.CreateAsync exactly like siteId (backend R3ContractTests C1: site alone is a 422).
    expect(body.siteId).toBe('site-1');
    expect(body.locationId).toBe('loc-9');
    expect(body.assetId).toBe('a-91');
    for (const gone of ['assetCode', 'urgency', 'occurredAt']) expect(ops[0].body).not.toHaveProperty(gone);

    // MR8-19-AC2: the EXACT safety wording, nothing softer
    expect(await screen.findByText('Not sent yet. Phone your supervisor if this is urgent')).toBeTruthy();
    // the provisional label from the R2 domain alphabet.
    // DISCLOSED EDIT, W5 close-out QA (K8-99 (2), K8-104): the label follows the mockup (scr-mob-request-new "Created
    // offline": "Saved as Draft A7F3"). Was: /Draft [alphabet]{4} \(number assigned when sent\)/. Kept: the R2 alphabet.
    expect(screen.getByText(/^Saved as Draft [23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}$/)).toBeTruthy();
  });

  // CONTRACT CORRECTION, R3 review (verify_779a03b #1, K8-39): the old "Work order" button silently ran the SAME save as
  // a request - it built a request while the label said work order. Offline work-order creation needs type/priority/
  // location pickers off downloaded lookups that are not plumbed yet (owed), so a permitted user now sees an HONEST line
  // ("a work order will be raised from this request when you are back online") instead of a mislabelled button. The P12
  // permission dimension is kept: the line shows only when the cached permission set carries work_orders.create.
  test('the Work order choice is offered only when the cached permission set allows (P12)', async () => {
    mockWorld = await createWorldAsync([conveyor, permissionsRequestOnly]);
    const R = requestNew();
    const first = await render(<R />);
    await screen.findByTestId('ww-request-asset');
    // Developer amendment (K8-67 (2) / K8-69, disclosed): offline work-order create is WIRED again over the downloaded
    // lookups, so the P12 rule now governs the real "Work order" choice; the interim "will be raised" line is gone.
    expect(screen.queryByText('Work order')).toBeNull(); // no work-order choice without work_orders.create
    expect(screen.queryByText(/work order will be raised/i)).toBeNull();
    // Developer tooling note (disclosed, RNTL async idiom): settle and unmount the async screen inside one act() so
    // its mount effect does not overlap the next render's act.
    await act(async () => { await Promise.resolve(); first.unmount(); });

    mockWorld = await createWorldAsync([conveyor, permissionsWithCreate]);
    await act(async () => { render(<R />); });
    await waitFor(() => expect(screen.getByText('Work order')).toBeTruthy()); // the real choice, with the permission
    expect(screen.queryByText(/work order will be raised/i)).toBeNull(); // the interim line is gone
  });
});
