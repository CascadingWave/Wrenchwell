// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_74739ad.md finding 8, screen half - my-day
// maps a 503 and a 429 problem to the new 'no_answer' state ("the server did not answer") and keeps 'refused' for a
// 403. Mock shape follows my-day.test.tsx; lives outside src/app so the route scan never sees it.
import { render, screen, waitFor } from '@testing-library/react-native';

const mockGet = jest.fn();
const mockHasAccess = jest.fn(() => true);
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({ get: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => mockHasAccess(),
}));

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn() },
}));

import MyDay from '../app/my-day';

const problem = (status: number) => ({ kind: 'problem', status, problem: { status }, replayed: false });

describe('F74-8 my-day: 5xx/429 read as no answer, 403 as refused', () => {
  beforeEach(() => { mockGet.mockReset(); mockHasAccess.mockReturnValue(true); });

  test.each([503, 429])('a %i problem shows "the server did not answer", never "refused"', async status => {
    mockGet.mockResolvedValueOnce(problem(status));
    await render(<MyDay />);
    // RED today: every non-network, non-401 problem wears the refused wording, contradicting the caption
    await waitFor(() => expect(screen.getByText('Could not load - the server did not answer')).toBeTruthy());
    expect(screen.queryByText(/server refused/)).toBeNull();
  });

  test('a 403 problem keeps the refused wording', async () => {
    mockGet.mockResolvedValueOnce(problem(403));
    await render(<MyDay />);
    await waitFor(() => expect(screen.getByText('Could not load - the server refused the request')).toBeTruthy());
    expect(screen.queryByText(/did not answer/)).toBeNull();
  });
});
