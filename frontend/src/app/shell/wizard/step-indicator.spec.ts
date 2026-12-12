import { TestBed } from '@angular/core/testing';
import { StepIndicator } from './step-indicator';

/**
 * UX1 Round A: the wizard step indicator (UI Standard v2 rule 10.2; contract "shell/wizard/step-indicator.ts").
 * Number, label and a visible state word per step, an icon per state, aria-current="step" on the current step only,
 * done steps are buttons (emit stepSelect with the 0-based index), and a phone summary "Step 2 of 5: <label>".
 */
type StepState = 'done' | 'current' | 'upcoming' | 'attention' | 'skipped';

const STEPS: { label: string; state: StepState }[] = [
  { label: 'Choose template', state: 'done' },
  { label: 'Upload CSV', state: 'current' },
  { label: 'Choose mode', state: 'upcoming' },
  { label: 'Dry run', state: 'attention' },
  { label: 'Commit batch', state: 'skipped' },
];

function render(steps = STEPS, heading?: string) {
  const f = TestBed.createComponent(StepIndicator);
  f.componentRef.setInput('steps', steps);
  if (heading !== undefined) f.componentRef.setInput('heading', heading);
  f.detectChanges();
  const el: HTMLElement = f.nativeElement;
  return { f, el, items: [...el.querySelectorAll('ol.wz-steps > li')] as HTMLElement[] };
}

/** The icon name of a ww-icon (the sprite reference '#i-<name>' of its <use>). */
function iconName(li: HTMLElement): string {
  const use = li.querySelector('ww-icon use');
  return (use?.getAttribute('href') ?? use?.getAttribute('xlink:href') ?? '').replace('#i-', '');
}

describe('StepIndicator (Standard 10.2)', () => {
  it('renders one li per step inside ol.wz-steps with number and label', () => {
    const { items } = render();
    expect(items.length).toBe(5);
    items.forEach((li, i) => {
      expect(li.textContent).toContain(String(i + 1));
      expect(li.textContent).toContain(STEPS[i].label);
    });
  });

  it('shows a visible state word for every state (never colour alone)', () => {
    const { items } = render();
    expect(items[0].textContent).toContain('Done');
    expect(items[1].textContent).toContain('Current');
    expect(items[2].textContent).toContain('Upcoming');
    expect(items[3].textContent).toContain('Needs attention');
    expect(items[4].textContent).toContain('Not needed');
  });

  it('gives each state its own aria-hidden icon: check, dot, circle, alert, dash', () => {
    const { items } = render();
    expect(items.map(iconName)).toEqual(['check', 'dot', 'circle', 'alert', 'dash']);
    for (const li of items) expect(li.querySelector('ww-icon')?.getAttribute('aria-hidden')).toBe('true');
  });

  it('puts aria-current="step" on the current step and on no other', () => {
    const { items } = render();
    expect(items[1].getAttribute('aria-current')).toBe('step');
    expect(items.filter((li) => li.hasAttribute('aria-current')).length).toBe(1);
  });

  it('makes only done steps buttons (type=button); upcoming, attention and skipped steps are not clickable', () => {
    const { items } = render();
    const done = items[0].querySelector('button');
    expect(done).not.toBeNull();
    expect(done!.getAttribute('type')).toBe('button');
    for (const li of items.slice(1)) {
      expect(li.querySelector('button')).toBeNull();
      expect(li.querySelector('a')).toBeNull();
    }
  });

  it('emits stepSelect with the 0-based index when a done step is clicked', () => {
    const steps: { label: string; state: StepState }[] = [
      { label: 'Choose template', state: 'done' },
      { label: 'Upload CSV', state: 'done' },
      { label: 'Choose mode', state: 'current' },
    ];
    const { f, items } = render(steps);
    const picked: number[] = [];
    f.componentInstance.stepSelect.subscribe((i: number) => picked.push(i));
    (items[1].querySelector('button') as HTMLButtonElement).click();
    (items[0].querySelector('button') as HTMLButtonElement).click();
    expect(picked).toEqual([1, 0]);
  });

  it('never emits for a step that is not done (clicking its text does nothing)', () => {
    const { f, items } = render();
    const picked: number[] = [];
    f.componentInstance.stepSelect.subscribe((i: number) => picked.push(i));
    items[2].click();
    items[3].click();
    expect(picked).toEqual([]);
  });

  it('shows the phone summary "Step 2 of 5: <current label>"', () => {
    const { el } = render();
    expect(el.querySelector('.wz-steps-phone')?.textContent?.replace(/\s+/g, ' ').trim()).toContain('Step 2 of 5: Upload CSV');
  });

  it('updates the phone summary and aria-current when the current step moves', () => {
    const { f, el } = render();
    const moved = STEPS.map((s, i) => ({ ...s, state: (i < 3 ? 'done' : i === 3 ? 'current' : 'upcoming') as StepState }));
    f.componentRef.setInput('steps', moved);
    f.detectChanges();
    const items = [...el.querySelectorAll('ol.wz-steps > li')];
    expect(items[3].getAttribute('aria-current')).toBe('step');
    expect(items[1].hasAttribute('aria-current')).toBe(false);
    expect(el.querySelector('.wz-steps-phone')?.textContent).toContain('Step 4 of 5: Dry run');
  });
});

describe('StepIndicator list name (UX1 accessibility walk A3)', () => {
  it('names the step list from listLabel (default "Steps")', () => {
    const f = TestBed.createComponent(StepIndicator);
    f.componentRef.setInput('steps', STEPS);
    f.detectChanges();
    const ol = (f.nativeElement as HTMLElement).querySelector('ol.wz-steps') as HTMLElement;
    expect(ol.getAttribute('aria-label')).toBe('Steps');
    (f.componentRef.setInput as (name: string, value: unknown) => void)('listLabel', 'Import steps');
    f.detectChanges();
    expect(ol.getAttribute('aria-label')).toBe('Import steps');
  });
});
