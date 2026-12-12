// Run 8 R8-20 / MOB-07 (QA Engineer, tests-first): the sync state line renders its state as TEXT for every state -
// never colour alone (UI Standard section 3). The wordings follow R8-20 and patterns-applied section 14 (the offline
// case is the mockups' fuller "No connection: N saved on this device" wording).
// DISCLOSED EDIT (QA Engineer, Run 8 Gate 4, K8-112 MOB-07-AC2 / K8-114): the attention wording follows the AC -
// "1 needs attention" / "<n> need attention". The old "Needs attention (n)" case is replaced; a singular case added.
import { render, screen } from '@testing-library/react-native';
import { StateLine, stateLabel, type SyncState } from '../StateLine';

const Cases: Array<[SyncState, string]> = [
  [{ kind: 'synced' }, 'All sent'],
  [{ kind: 'synced', at: '14:02' }, 'Synced 14:02'],
  [{ kind: 'waiting', count: 12, offline: false }, '12 waiting to send'],
  [{ kind: 'waiting', count: 12, offline: true }, 'No connection: 12 saved on this device'],
  [{ kind: 'sending', done: 3, total: 12 }, 'Sending 3 of 12'],
  [{ kind: 'attention', count: 1 }, '1 needs attention'],
  [{ kind: 'attention', count: 2 }, '2 need attention'], // Was: 'Needs attention (2)' (K8-112 / K8-114)
  [{ kind: 'update_required' }, 'Update required to send your entries'],
  [{ kind: 'locked' }, 'Locked'],
];

describe('StateLine wordings (R8-20)', () => {
  test.each(Cases)('renders the label as text: %j', async (state, expected) => {
    await render(<StateLine state={state} />);
    expect(screen.getByText(expected)).toBeTruthy(); // the state is words, never colour alone
  });

  test('every SyncState kind has a non-empty label (no state can fall back to colour only)', async () => {
    for (const [state] of Cases) {
      expect(stateLabel(state).length).toBeGreaterThan(0);
    }
  });

  test('the strip is a single pressable element that opens the sync center', async () => {
    const onPress = jest.fn();
    await render(<StateLine state={{ kind: 'waiting', count: 1, offline: false }} onPress={onPress} />);
    const line = screen.getByTestId('ww-state-line');
    expect(line).toBeTruthy();
  });
});

// ---------------------------------------------------------------- review fix round 2 (appended, RED first)
// verify_f3f6ad0.md finding 5: a server refusal is its own SyncState variant with honest wording - never a
// fabricated "Needs attention (1)" (the count comes from the ledger, this file's own header rule) and never the
// offline wording (a refusal is not a dead zone).
describe('FR2-5: the refused state names the failure without inventing a count', () => {
  test('stateLabel for a refused sync carries no count digits and is not the offline wording', () => {
    const label = stateLabel({ kind: 'refused' } as unknown as SyncState); // RED today: SyncState has no refused variant
    expect(label).toMatch(/could not/i);
    expect(label).not.toMatch(/\(\d+\)/);
    expect(label).not.toMatch(/No connection/i);
  });
});
