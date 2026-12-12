import { TestBed } from '@angular/core/testing';
import { StatusTracker, purgeTracker, transferTracker } from './status-tracker';

/**
 * UX1 Round A: the read-only status tracker for records moved by different people (UI Standard v2 rule 10.8; contract
 * "shell/wizard/status-tracker.ts"): number, label, visible state word and icon per step, aria-current="step" on the
 * current (or rejected / cancelled / withdrawn / suspended) step, no buttons or links; transferTracker and purgeTracker map
 * the stored statuses to the steps of the Standard 10.9 table.
 */
type TrackerState = 'done' | 'current' | 'upcoming' | 'skipped' | 'rejected' | 'cancelled' | 'withdrawn' | 'suspended';
type TrackerStep = { label: string; state: TrackerState; stateWord?: string };

function render(steps: TrackerStep[]) {
  const f = TestBed.createComponent(StatusTracker);
  f.componentRef.setInput('steps', steps);
  f.detectChanges();
  const el: HTMLElement = f.nativeElement;
  return { f, el, items: [...el.querySelectorAll('ol.wz-tracker > li')] as HTMLElement[] };
}

const states = (steps: TrackerStep[]) => steps.map((s) => s.state);
const labels = (steps: TrackerStep[]) => steps.map((s) => s.label);

describe('transferTracker (Standard 10.9: Requested, Approved, Completed)', () => {
  it('always returns the three steps in order', () => {
    for (const s of ['requested', 'approved', 'completed', 'rejected', 'cancelled'] as const) {
      expect(labels(transferTracker(s))).toEqual(['Requested', 'Approved', 'Completed']);
    }
  });

  it('maps each transfer status to its step states', () => {
    expect(states(transferTracker('requested'))).toEqual(['done', 'current', 'upcoming']);
    expect(states(transferTracker('approved'))).toEqual(['done', 'done', 'current']);
    expect(states(transferTracker('completed'))).toEqual(['done', 'done', 'done']);
    expect(states(transferTracker('rejected'))).toEqual(['done', 'rejected', 'skipped']);
    expect(states(transferTracker('cancelled'))).toEqual(['done', 'cancelled', 'skipped']);
  });
});

describe('purgeTracker (Standard 10.9: Draft and preview, Approved, Executed)', () => {
  it('always returns the three steps in order', () => {
    expect(labels(purgeTracker('draft', false))).toEqual(['Draft and preview', 'Approved', 'Executed']);
    expect(labels(purgeTracker('withdrawn', false))).toEqual(['Draft and preview', 'Approved', 'Executed']);
  });

  it('maps stored status plus the executed flag to step states', () => {
    expect(states(purgeTracker('draft', false))).toEqual(['current', 'upcoming', 'upcoming']);
    expect(states(purgeTracker('approved', false))).toEqual(['done', 'current', 'upcoming']);
    expect(states(purgeTracker('approved', true))).toEqual(['done', 'done', 'done']);
    expect(states(purgeTracker('suspended', false))).toEqual(['done', 'suspended', 'upcoming']);
    expect(states(purgeTracker('withdrawn', false))).toEqual(['done', 'withdrawn', 'skipped']);
  });
});

describe('StatusTracker (Standard 10.8)', () => {
  it('renders number, label and the visible state word per step', () => {
    const { items } = render(transferTracker('requested'));
    expect(items.length).toBe(3);
    expect(items[0].textContent).toContain('1');
    expect(items[0].textContent).toContain('Requested');
    expect(items[0].textContent).toContain('Done');
    expect(items[1].textContent).toContain('2');
    expect(items[1].textContent).toContain('Approved');
    expect(items[1].textContent).toContain('Current');
    expect(items[2].textContent).toContain('3');
    expect(items[2].textContent).toContain('Upcoming');
  });

  it('shows Rejected, Cancelled, Withdrawn, Suspended and Not needed as words', () => {
    expect(render(transferTracker('rejected')).items[1].textContent).toContain('Rejected');
    expect(render(transferTracker('rejected')).items[2].textContent).toContain('Not needed');
    expect(render(transferTracker('cancelled')).items[1].textContent).toContain('Cancelled');
    expect(render(purgeTracker('withdrawn', false)).items[1].textContent).toContain('Withdrawn');
    expect(render(purgeTracker('suspended', false)).items[1].textContent).toContain('Suspended');
  });

  it('uses a stateWord override when given', () => {
    const { items } = render([{ label: 'Approved', state: 'current', stateWord: 'Awaiting approval' }]);
    expect(items[0].textContent).toContain('Awaiting approval');
  });

  it('puts aria-current="step" on the current step only', () => {
    const { items } = render(transferTracker('approved'));
    expect(items[2].getAttribute('aria-current')).toBe('step');
    expect(items.filter((li) => li.hasAttribute('aria-current')).length).toBe(1);
  });

  it('puts aria-current="step" on the rejected / cancelled / withdrawn / suspended step', () => {
    expect(render(transferTracker('rejected')).items[1].getAttribute('aria-current')).toBe('step');
    expect(render(transferTracker('cancelled')).items[1].getAttribute('aria-current')).toBe('step');
    expect(render(purgeTracker('withdrawn', false)).items[1].getAttribute('aria-current')).toBe('step');
    expect(render(purgeTracker('suspended', false)).items[1].getAttribute('aria-current')).toBe('step');
  });

  it('when everything is done, aria-current is on the last step', () => {
    const { items } = render(transferTracker('completed'));
    expect(items[2].getAttribute('aria-current')).toBe('step');
    expect(items.filter((li) => li.hasAttribute('aria-current')).length).toBe(1);
    const purge = render(purgeTracker('approved', true)).items;
    expect(purge[2].getAttribute('aria-current')).toBe('step');
  });

  it('has an aria-hidden icon per step and no navigation (no buttons, no links)', () => {
    const { el, items } = render(transferTracker('rejected'));
    for (const li of items) expect(li.querySelector('ww-icon')?.getAttribute('aria-hidden')).toBe('true');
    expect(el.querySelector('button')).toBeNull();
    expect(el.querySelector('a')).toBeNull();
  });
});
