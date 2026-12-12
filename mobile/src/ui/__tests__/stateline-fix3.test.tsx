// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_74739ad.md finding 8 - the state line gains
// kind 'no_answer' for a server that could NOT answer (5xx, 429), labelled exactly
// "Could not load - the server did not answer"; 'refused' stays for a real refusal (4xx). UI Standard honesty rule:
// the label and the caption must not contradict.
import { render, screen } from '@testing-library/react-native';
import { StateLine, stateLabel, type SyncState } from '../StateLine';

describe('F74-8: no_answer is its own honest state', () => {
  test('stateLabel for no_answer is exactly "Could not load - the server did not answer"', () => {
    // RED today: SyncState has no no_answer member and stateLabel cannot answer it
    expect(stateLabel({ kind: 'no_answer' } as unknown as SyncState)).toBe('Could not load - the server did not answer');
  });

  test('refused keeps its wording (a 4xx really was refused)', () => {
    expect(stateLabel({ kind: 'refused' })).toBe('Could not load - the server refused the request');
  });

  test('the no_answer line renders its text (icon plus words, never colour alone)', async () => {
    await render(<StateLine state={{ kind: 'no_answer' } as unknown as SyncState} />);
    expect(screen.getByText('Could not load - the server did not answer')).toBeTruthy();
  });
});
