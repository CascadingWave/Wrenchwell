import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { WizardFrame } from './wizard-frame';
import { AppDialog } from '../app-dialog';
import type { MockInstance } from 'vitest';

/**
 * UX1 Round A: the shared wizard frame (UI Standard v2 rules 10.2, 10.3, 9.4, 9.10; contract "shell/wizard/wizard-frame.ts").
 * Next / Back / Cancel in the action bar (Cancel, Back, primary), no Back on step 1 or when backAllowed is false, Cancel
 * asks through the app dialog only when dirty (never window.confirm), Esc = Cancel, a disabled primary carries its reason
 * (aria-describedby), the error summary takes focus, and a step change moves focus to #wz-step-h and announces
 * "Step n of N: label" in the polite live region .wz-live.
 */
type StepState = 'done' | 'current' | 'upcoming' | 'attention' | 'skipped';

const LABELS = ['Choose template', 'Upload CSV', 'Choose mode', 'Dry run', 'Commit batch'];

function stepsAt(current: number): { label: string; state: StepState }[] {
  return LABELS.map((label, i) => ({ label, state: i + 1 < current ? 'done' : i + 1 === current ? 'current' : 'upcoming' }));
}

@Component({
  imports: [WizardFrame],
  template: `
    <ww-wizard-frame
      [steps]="steps()"
      [current]="current()"
      [primaryLabel]="primaryLabel()"
      [dirty]="dirty()"
      recordName="Import IMP-12"
      [backAllowed]="backAllowed()"
      [primaryDisabledReason]="reason()"
      [errors]="errors()"
      (next)="events.push('next')"
      (back)="events.push('back')"
      (cancelled)="events.push('cancelled')"
      (stepSelect)="events.push('select:' + $event)"
    >
      <h2 id="wz-step-h" tabindex="-1">{{ steps()[current() - 1].label }}</h2>
      <label for="wz-field">Template</label><input id="wz-field" />
    </ww-wizard-frame>
  `,
})
class Host {
  readonly current = signal(1);
  readonly steps = signal(stepsAt(1));
  readonly primaryLabel = signal('Next');
  readonly dirty = signal(false);
  readonly backAllowed = signal(true);
  readonly reason = signal('');
  readonly errors = signal<string[]>([]);
  readonly events: string[] = [];

  go(n: number): void {
    this.current.set(n);
    this.steps.set(stepsAt(n));
  }
}

const settle = async () => {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
};

describe('WizardFrame (Standard 10.3 Back, Next, Cancel)', () => {
  let f: ComponentFixture<Host>;
  let host: Host;
  let el: HTMLElement;
  let confirmLeave: ReturnType<typeof vi.fn>;
  let confirmSpy: MockInstance<(message?: string) => boolean>;

  const bar = () => el.querySelector('.wz-bar') as HTMLElement;
  const buttons = () => [...bar().querySelectorAll('button')] as HTMLButtonElement[];
  const button = (text: string) => buttons().find((b) => b.textContent?.trim() === text);

  beforeEach(() => {
    confirmLeave = vi.fn();
    TestBed.configureTestingModule({ providers: [{ provide: AppDialog, useValue: { confirmLeave } }] });
    confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(true);
    f = TestBed.createComponent(Host);
    host = f.componentInstance;
    el = f.nativeElement;
    document.body.appendChild(el); // focus assertions need the fixture in the document
    f.detectChanges();
  });

  afterEach(() => {
    el.remove();
    confirmSpy.mockRestore();
  });

  it('renders the step indicator and the projected step body', () => {
    expect(el.querySelector('ww-step-indicator')).not.toBeNull();
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Choose template');
    expect(el.querySelector('#wz-field')).not.toBeNull();
  });

  it('step 1: Cancel and the primary, no Back; order is Cancel then primary', () => {
    expect(button('Back')).toBeUndefined();
    expect(buttons().map((b) => b.textContent?.trim())).toEqual(['Cancel', 'Next']);
  });

  it('later steps: Cancel, Back, primary from left to right', () => {
    host.go(3);
    f.detectChanges();
    expect(buttons().map((b) => b.textContent?.trim())).toEqual(['Cancel', 'Back', 'Next']);
  });

  it('no Back when backAllowed is false (a flow rule forbids going back)', () => {
    host.go(3);
    host.backAllowed.set(false);
    f.detectChanges();
    expect(button('Back')).toBeUndefined();
    expect(button('Cancel')).toBeDefined();
  });

  it('the last step shows the specific verb as the primary', () => {
    host.go(5);
    host.primaryLabel.set('Commit batch');
    f.detectChanges();
    expect(button('Commit batch')).toBeDefined();
    expect(button('Next')).toBeUndefined();
  });

  it('Next emits next, Back emits back', () => {
    host.go(2);
    f.detectChanges();
    button('Next')!.click();
    button('Back')!.click();
    expect(host.events).toEqual(['next', 'back']);
  });

  it('Cancel when not dirty emits cancelled at once, without any dialog', () => {
    button('Cancel')!.click();
    expect(host.events).toEqual(['cancelled']);
    expect(confirmLeave).not.toHaveBeenCalled();
    expect(confirmSpy).not.toHaveBeenCalled();
  });

  it('Cancel when dirty asks through AppDialog.confirmLeave(recordName); Keep editing emits nothing', async () => {
    host.dirty.set(true);
    f.detectChanges();
    confirmLeave.mockResolvedValue('keep');
    button('Cancel')!.click();
    await settle();
    expect(confirmLeave).toHaveBeenCalledTimes(1);
    expect(confirmLeave).toHaveBeenCalledWith('Import IMP-12');
    expect(host.events).toEqual([]);
    expect(confirmSpy).not.toHaveBeenCalled();
  });

  it('Cancel when dirty and Leave and discard emits cancelled', async () => {
    host.dirty.set(true);
    f.detectChanges();
    confirmLeave.mockResolvedValue('discard');
    button('Cancel')!.click();
    await settle();
    expect(host.events).toEqual(['cancelled']);
    expect(confirmSpy).not.toHaveBeenCalled();
  });

  it('Esc inside the frame behaves as Cancel (not dirty: cancelled at once)', () => {
    (el.querySelector('#wz-field') as HTMLElement).dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    expect(host.events).toEqual(['cancelled']);
  });

  it('Esc inside the frame behaves as Cancel (dirty: asks first)', async () => {
    host.dirty.set(true);
    f.detectChanges();
    confirmLeave.mockResolvedValue('discard');
    (el.querySelector('#wz-field') as HTMLElement).dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await settle();
    expect(confirmLeave).toHaveBeenCalledWith('Import IMP-12');
    expect(host.events).toEqual(['cancelled']);
    expect(confirmSpy).not.toHaveBeenCalled();
  });

  it('a disabled primary shows its reason beside it and is linked with aria-describedby (Standard 9.4)', () => {
    host.reason.set('Read only for your role. Ask an administrator to start imports.');
    f.detectChanges();
    const primary = button('Next')!;
    expect(primary.disabled).toBe(true);
    const ids = (primary.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
    expect(ids.length).toBeGreaterThan(0);
    const described = ids.map((id) => el.querySelector(`#${id}`)?.textContent ?? '').join(' ');
    expect(described).toContain('Read only for your role. Ask an administrator to start imports.');
    expect(bar().textContent).toContain('Read only for your role.');
    primary.click();
    expect(host.events).toEqual([]);
  });

  it('an enabled primary has no disabled reason', () => {
    const primary = button('Next')!;
    expect(primary.disabled).toBe(false);
    expect(primary.hasAttribute('aria-describedby')).toBe(false);
  });

  it('errors render an error summary with role="alert" that takes focus', async () => {
    expect(el.querySelector('.wz-errsum')).toBeNull();
    host.errors.set(['Choose a template.', 'The file is empty.']);
    f.detectChanges();
    await settle();
    const sum = el.querySelector('.wz-errsum') as HTMLElement;
    expect(sum).not.toBeNull();
    expect(sum.getAttribute('role')).toBe('alert');
    expect(sum.textContent).toContain('Choose a template.');
    expect(sum.textContent).toContain('The file is empty.');
    expect(sum === document.activeElement || sum.contains(document.activeElement)).toBe(true);
  });

  it('on a step change, focus moves to #wz-step-h and the live region reads "Step 2 of 5: Upload CSV"', async () => {
    host.go(2);
    f.detectChanges();
    await settle();
    f.detectChanges();
    expect(document.activeElement?.id).toBe('wz-step-h');
    const live = el.querySelector('.wz-live') as HTMLElement;
    expect(live).not.toBeNull();
    expect(live.getAttribute('aria-live') === 'polite' || live.getAttribute('role') === 'status').toBe(true);
    expect(live.textContent?.replace(/\s+/g, ' ').trim()).toBe('Step 2 of 5: Upload CSV');
  });

  it('a frame first shown at a later step announces it and focuses the heading when arrive() is called (a step per route)', async () => {
    host.go(3);
    const fresh = TestBed.createComponent(Host);
    fresh.componentInstance.go(3);
    fresh.detectChanges();
    document.body.appendChild(fresh.nativeElement);
    await settle();
    const frame = fresh.debugElement.query((d) => d.componentInstance instanceof WizardFrame).componentInstance as WizardFrame;
    expect((fresh.nativeElement.querySelector('.wz-live') as HTMLElement).textContent?.trim()).toBe('');
    frame.arrive();
    fresh.detectChanges();
    await settle();
    expect((fresh.nativeElement.querySelector('.wz-live') as HTMLElement).textContent?.trim()).toBe('Step 3 of 5: Choose mode');
    expect(document.activeElement?.id).toBe('wz-step-h');
    fresh.nativeElement.remove();
  });

  it('a done step in the indicator re-emits stepSelect', () => {
    host.go(3);
    f.detectChanges();
    const doneButton = el.querySelector('ww-step-indicator li button') as HTMLButtonElement;
    doneButton.click();
    expect(host.events).toEqual(['select:0']);
  });
});
