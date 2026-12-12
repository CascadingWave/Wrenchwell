// Run 8 MR8-18 / R8-27 conflict, rejected, held and sync-center views (QA Engineer, tests first, RED until src/sync/ui
// exists). Kept OUTSIDE src/app so the expo-router route scan never sees a test file. Contract assumption M8 in
// src/testing/r2Contract.ts: presentational components; the thin screens wrap them. Red reason today:
// "not implemented: ../sync/ui arrives in R2 (MR8-18)". Few, plain choices (Rosalie lens).
import type { ComponentType } from 'react';
import { render, screen, userEvent } from '@testing-library/react-native';
import { load, newOp } from '../testing/r2Contract';
import type { OpState, QueueOp } from '../store/types';

type Conflict = { field: string; deviceValue: string; serverValue: string; changedBy: string; changedAt: string };
type UiModule = {
  ConflictView: ComponentType<{ conflict: Conflict; onKeepMine: (reason: string) => void; onKeepTheirs: () => void; onDecideLater: () => void }>;
  RejectedView: ComponentType<{ reason: string; entryLabel: string; onEdit: () => void }>;
  HeldView: ComponentType<{ status: 'held' | 'accepted' | 'rejected'; decisionReason?: string; entryLabel: string }>;
  SyncCenter: ComponentType<{ ops: QueueOp[]; onOpen: (opId: string) => void }>;
};

const UI = () => load<UiModule>('../sync/ui', 'MR8-18');

const stepConflict: Conflict = { field: 'Belt tension', deviceValue: 'Pass', serverValue: 'Fail', changedBy: 'Pat Planner', changedAt: '13:20' };

describe('ConflictView (MR8-18-AC1, AC2)', () => {
  test('shows both values, who changed it and when, and the three plain choices', async () => {
    const { ConflictView } = UI();
    await render(<ConflictView conflict={stepConflict} onKeepMine={jest.fn()} onKeepTheirs={jest.fn()} onDecideLater={jest.fn()} />);
    expect(screen.getByText('Your value')).toBeTruthy();
    expect(screen.getByText('Server value')).toBeTruthy();
    expect(screen.getByText('Pass')).toBeTruthy();
    expect(screen.getByText('Fail')).toBeTruthy();
    expect(screen.getByText(/Pat Planner/)).toBeTruthy();
    expect(screen.getByText(/13:20/)).toBeTruthy();
    for (const label of ['Keep mine', 'Keep theirs', 'Decide later']) expect(screen.getByRole('button', { name: label })).toBeTruthy();
  });

  test('keep mine asks for a reason and passes it on; without a reason it does not submit', async () => {
    const { ConflictView } = UI();
    const keepMine = jest.fn();
    await render(<ConflictView conflict={stepConflict} onKeepMine={keepMine} onKeepTheirs={jest.fn()} onDecideLater={jest.fn()} />);
    const user = userEvent.setup();
    await user.press(screen.getByRole('button', { name: 'Keep mine' }));
    await user.press(screen.getByRole('button', { name: /Send|Confirm/ }));
    expect(keepMine).not.toHaveBeenCalled(); // a correction without a reason is not allowed
    await user.type(screen.getByTestId('ww-conflict-reason'), 'Belt re-tensioned and checked');
    await user.press(screen.getByRole('button', { name: /Send|Confirm/ }));
    expect(keepMine).toHaveBeenCalledWith('Belt re-tensioned and checked');
  });

  test('keep theirs and decide later call their own handlers only', async () => {
    const { ConflictView } = UI();
    const keepTheirs = jest.fn();
    const later = jest.fn();
    await render(<ConflictView conflict={stepConflict} onKeepMine={jest.fn()} onKeepTheirs={keepTheirs} onDecideLater={later} />);
    const user = userEvent.setup();
    await user.press(screen.getByRole('button', { name: 'Keep theirs' }));
    await user.press(screen.getByRole('button', { name: 'Decide later' }));
    expect(keepTheirs).toHaveBeenCalledTimes(1);
    expect(later).toHaveBeenCalledTimes(1);
  });
});

describe('RejectedView and HeldView (MR8-18-AC3, MOB-10-AC3)', () => {
  test('a rejected entry shows the server reason and stays editable', async () => {
    const { RejectedView } = UI();
    const onEdit = jest.fn();
    await render(<RejectedView reason="Give a reason for this late entry." entryLabel="Time 1.5 h, WO-2026-001482" onEdit={onEdit} />);
    expect(screen.getByText(/Give a reason for this late entry\./)).toBeTruthy();
    expect(screen.getByText(/WO-2026-001482/)).toBeTruthy();
    await userEvent.setup().press(screen.getByRole('button', { name: 'Edit' }));
    expect(onEdit).toHaveBeenCalledTimes(1);
  });

  test('a held item reads "Held for administrator review"; after a rejection it reads the decision with the entry kept readable', async () => {
    const { HeldView } = UI();
    await render(<HeldView status="held" entryLabel="Time 2 h on WO-2026-001482" />);
    expect(screen.getByText('Held for administrator review')).toBeTruthy();
    await render(<HeldView status="rejected" decisionReason="Duplicate of entry from 14:02" entryLabel="Time 2 h on WO-2026-001482" />);
    expect(screen.getByText('Rejected: Duplicate of entry from 14:02')).toBeTruthy();
    expect(screen.getByText(/Time 2 h on WO-2026-001482/)).toBeTruthy();
  });
});

describe('SyncCenter (MR8-18-AC4, R8-27: nothing silent)', () => {
  const op = (opId: string, state: OpState): QueueOp => ({ ...newOp(opId, 'wo-' + opId), seq: 1, state, attempts: 0 });

  test('every op that is not applied is listed in a visible state; applied ones are not counted as waiting', async () => {
    const { SyncCenter } = UI();
    const ops = [op('c1', 'conflict'), op('r1', 'rejected'), op('q1', 'quarantined'), op('w1', 'queued'), op('n1', 'needs_attention'), op('a1', 'applied')];
    await render(<SyncCenter ops={ops} onOpen={jest.fn()} />);
    for (const id of ['c1', 'r1', 'q1', 'w1', 'n1']) expect(screen.getByTestId('ww-op-' + id)).toBeTruthy();
    expect(screen.queryByTestId('ww-op-a1')).toBeNull();
  });

  test('a decide-later conflict stays listed (nothing leaves without a decision)', async () => {
    const { SyncCenter } = UI();
    const onOpen = jest.fn();
    await render(<SyncCenter ops={[op('c2', 'conflict')]} onOpen={onOpen} />);
    await userEvent.setup().press(screen.getByTestId('ww-op-c2'));
    expect(onOpen).toHaveBeenCalledWith('c2');
    expect(screen.getByTestId('ww-op-c2')).toBeTruthy();
  });
});
