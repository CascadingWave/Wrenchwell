// Run 8 R1b-delta review finding 8 (QA Engineer, tests-first, RED): my-day renders the REAL server contract.
// verify_3c8e7e6.md section 8: MyDayView carries items[].dueLocalDate (PlanningContracts.cs), not dueDate, and a
// non-network failure must not wear the offline wording (UI Standard: unavailable never reads as zero/offline).
// This file lives OUTSIDE src/app so the expo-router route scan never sees it.
import { render, screen, waitFor } from '@testing-library/react-native';

const mockGet = jest.fn();
const mockHasAccess = jest.fn(() => true);
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({ get: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => mockHasAccess(), // review fix 2 (finding 5): the 401 path decides from the session
}));

// review fix 2 (finding 5): the 401 path must route to sign-in (mock shape follows signin.test.tsx)
const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn() },
}));

import MyDay from '../app/my-day';

const RealMyDayView = {
  siteTzId: 'America/Chicago',
  localDate: '2026-11-12',
  order: ['wo-1'],
  items: [{ id: 'wo-1', number: 'WO-000031', title: 'Pump bearing check', status: 'In progress', dueLocalDate: '2026-11-14' }],
  reassignedAway: [],
};

describe('scr-mob-myday contract (F8)', () => {
  beforeEach(() => mockGet.mockReset());

  test('the due date renders from the real MyDayView shape (dueLocalDate)', async () => {
    mockGet.mockResolvedValueOnce({ kind: 'ok', status: 200, body: RealMyDayView, replayed: false });
    await render(<MyDay />);

    await waitFor(() => expect(screen.getByTestId('ww-myday-row')).toBeTruthy());
    expect(screen.getByText(/WO-000031/)).toBeTruthy();
    // RED today: the component types dueDate, so the server's dueLocalDate never renders
    expect(screen.getByText(/2026-11-14/)).toBeTruthy();
  });

  test('a server problem (500) shows an error that does NOT claim offline or "0 saved"', async () => {
    mockGet.mockResolvedValueOnce({ kind: 'problem', status: 500, problem: { status: 500, title: 'Server error' }, replayed: false });
    await render(<MyDay />);

    await waitFor(() => expect(screen.getByText('Your list is unavailable right now.')).toBeTruthy());
    // RED today: every failure wears the no-connection wording and a "0 waiting (offline)" state line
    expect(screen.queryByText(/No connection/)).toBeNull();
    expect(screen.queryByText(/0 saved/)).toBeNull();
  });

  test('Sibling_F8: a network failure still shows the offline wording', async () => {
    mockGet.mockResolvedValueOnce({ kind: 'network', error: 'fetch_failed' });
    await render(<MyDay />);

    await waitFor(() => expect(screen.getByText('Your list is unavailable right now.')).toBeTruthy());
    // Developer adjustment: both the state line and the caption carry the wording - two matches is the correct render
    expect(screen.getAllByText(/No connection/).length).toBeGreaterThanOrEqual(1);
  });
});

// ---------------------------------------------------------------- review fix round 2 (appended, RED first)
// verify_f3f6ad0.md finding 5: the refused branch sets { kind: 'attention', count: 1 } from a CONSTANT, so the
// state line claims "Needs attention (1)" when no queue entry needs attention (the count comes from the ledger,
// StateLine.tsx's own header rule); and a 401 on an ended session leaves the user on a dead Retry loop instead of
// routing to sign-in. The offline-wording sibling stays the existing Sibling_F8 test above - not duplicated.
describe('FR2-5: a refusal never fabricates a count and an ended session routes to sign-in', () => {
  beforeEach(() => {
    mockGet.mockReset();
    mockReplace.mockClear();
    mockHasAccess.mockReturnValue(true);
  });

  test('a 500 problem answer never renders a "Needs attention (N)" count', async () => {
    mockGet.mockResolvedValueOnce({ kind: 'problem', status: 500, problem: { status: 500, title: 'Server error' }, replayed: false });
    await render(<MyDay />);

    await waitFor(() => expect(screen.getByText('Your list is unavailable right now.')).toBeTruthy());
    // RED today: the refused branch invents { kind: 'attention', count: 1 }
    expect(screen.queryByText(/Needs attention \(\d+\)/)).toBeNull();
  });

  test('a 401 problem answer with no access token routes to sign-in, not a dead Retry loop', async () => {
    mockHasAccess.mockReturnValue(false); // the refresh was refused: the session has ended
    mockGet.mockResolvedValueOnce({ kind: 'problem', status: 401, problem: { status: 401, title: 'Sign in to continue.' }, replayed: false });
    await render(<MyDay />);

    // RED today: no screen reacts to the ended session (hasAccess is used only in app/index.tsx)
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/sign-in'));
  });
});
