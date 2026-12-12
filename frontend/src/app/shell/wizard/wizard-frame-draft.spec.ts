import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { AppDialog } from '../app-dialog';
import { WizardFrame } from './wizard-frame';

/**
 * UX1 Round B (Developer): flows with a server draft (Standard 10.3, 10.4). Cancel always asks when a draft exists, even
 * with nothing newly typed, and offers Save draft and leave; Leave and discard emits cancelled, Save draft emits keptDraft.
 */
@Component({
  imports: [WizardFrame],
  template: `<ww-wizard-frame [steps]="[{ label: 'Choose mode', state: 'current' }]" [current]="1" [dirty]="false" [draftable]="true"
    recordName="Import IMP-12" (cancelled)="events.push('cancelled')" (keptDraft)="events.push('draft')"><h2 id="wz-step-h">Choose mode</h2></ww-wizard-frame>`,
})
class Host {
  readonly events: string[] = [];
  readonly x = signal(0);
}

const settle = async () => {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
};

describe('WizardFrame with a server draft (Standard 10.3)', () => {
  for (const [choice, expected] of [['draft', ['draft']], ['discard', ['cancelled']], ['keep', []]] as const) {
    it(`Cancel with nothing typed still asks (draft option); ${choice} -> ${expected.join(',') || 'nothing'}`, async () => {
      const confirmLeave = vi.fn(async () => choice);
      TestBed.configureTestingModule({ providers: [{ provide: AppDialog, useValue: { confirmLeave } }] });
      const f = TestBed.createComponent(Host);
      f.detectChanges();
      const cancel = [...(f.nativeElement as HTMLElement).querySelectorAll('.wz-bar button')].find((b) => b.textContent?.trim() === 'Cancel') as HTMLButtonElement;
      cancel.click();
      await settle();
      expect(confirmLeave).toHaveBeenCalledWith('Import IMP-12', { draft: true });
      expect(f.componentInstance.events).toEqual([...expected]);
    });
  }
});
