import { TestBed } from '@angular/core/testing';
import { Api } from '../../core/api';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { PersonCertBadge } from '../identity/person-cert-badge';
import { StampChips, stampOf } from '../identity/stamp-chips';
import { layoutFields, stampFieldsOf } from '../pack-records/pack-models';
import { R5SignDialog } from './refrigerant-r5';

/**
 * Run 14 R6 (builder H29): the R5 delta finding 1 (a completed final signature saves only the signed page form, by its key, never every form of
 * the page) and the thin R6 pieces: the person certification badge words (never a number, never a claim), the stamp chips of a saved record
 * and the stamp field kind kept out of the forms (read only, spec 2.6).
 */
async function settle(h: { detectChanges(): void }, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    h.detectChanges();
    await new Promise((r) => setTimeout(r, 0));
  }
}

describe('Run 14 R6: R5 delta finding 1 (the sign dialog saves only its form)', () => {
  let root: HTMLElement;
  beforeEach(() => {
    root = document.createElement('div');
    root.className = 'ww-app';
    root.innerHTML = '<main><form data-ww-form="ref-r5-151"><input id="a"></form><form data-ww-form="other-form"><input id="b"></form></main>';
    document.body.appendChild(root);
  });
  afterEach(() => root.remove());

  it('R14R6_SIGN_GivenTwoDirtyForms_WhenTheFinalSignatureCompletes_ThenOnlyTheSignedFormIsSaved', async () => {
    const calls: string[] = [];
    TestBed.configureTestingModule({
      imports: [R5SignDialog],
      providers: [
        { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } },
        { provide: Api, useValue: { get: vi.fn(async () => ({ id: 'r1', recordVersion: 2, status: 'draft' })), post: vi.fn(async (p: string) => { calls.push(p); return {}; }) } },
      ],
    });
    const dirty = TestBed.inject(DirtyTracker);
    for (const id of ['a', 'b']) document.getElementById(id)!.dispatchEvent(new Event('input', { bubbles: true }));
    expect(dirty.isDirty('ref-r5-151') && dirty.isDirty('other-form')).toBe(true);
    const h = TestBed.createComponent(R5SignDialog);
    h.componentRef.setInput('recordId', 'r1');
    h.componentRef.setInput('formKey', 'ref-r5-151');
    let done: boolean | null = null;
    h.componentInstance.done.subscribe((v: boolean) => (done = v));
    await settle(h);
    h.componentInstance.pw.set('secret-pw');
    await h.componentInstance.sign();
    expect(calls).toEqual(['/pack-records/r1/signatures']);
    expect(done).toBe(true);
    expect(dirty.isDirty('ref-r5-151'), 'the signed form is saved').toBe(false);
    expect(dirty.isDirty('other-form'), 'another form of the page keeps its unsaved state').toBe(true);
  });
});

describe('Run 14 R6: the certification badge, the stamp chips and the stamp field kind', () => {
  it('R14R6_BADGE_GivenEachState_WhenShown_ThenWordsOnRecordAndNeverANumber', async () => {
    TestBed.configureTestingModule({ imports: [PersonCertBadge] });
    const h = TestBed.createComponent(PersonCertBadge);
    const text = async (c: unknown) => { h.componentRef.setInput('certification', c); await settle(h, 2); return (h.nativeElement as HTMLElement).textContent?.trim() ?? ''; };
    expect(await text({ state: 'certified', types: ['Refrigerant technician Type II'] })).toBe('Refrigerant technician Type II');
    expect(await text({ state: 'none', types: [] })).toBe('No certification');
    expect(await text({ state: 'suspended', types: [] })).toBe('Suspended');
    expect(await text({ state: 'revoked' })).toBe('Revoked');
    expect(await text({ state: 'expired' })).toBe('Expired');
    expect(await text({ state: 'apprentice', types: ['Apprentice (supervised)'] })).toBe('Apprentice');
    expect(await text(null)).toBe('');
    expect((h.nativeElement as HTMLElement).querySelector('[data-testid="cert-badge"]')).toBeNull();
  });

  it('R14R6_CHIPS_GivenAStampText_WhenShown_ThenTheTypesAsThatDayAndTheWarnings', async () => {
    TestBed.configureTestingModule({ imports: [StampChips] });
    const h = TestBed.createComponent(StampChips);
    const stamp = JSON.stringify({ v: 1, as_of: '2027-04-12', basis: 'history', role: 'certified',
      performer: { user_id: 'u1', name: 'Dana Whitfield', certs: [{ type: 'Refrigerant technician Type II', number: 'T2-00417', issuer: 'Program A', status: 'active' }] }, supervisor: null, flags: [] });
    h.componentRef.setInput('stamp', stamp);
    h.componentRef.setInput('warnings', [{ code: 'apprentice_no_supervisor', message: 'x', userId: 'u1' }]);
    await settle(h, 2);
    const el = h.nativeElement as HTMLElement;
    const chips = [...el.querySelectorAll('[data-testid="stamp-chip"]')].map((c) => c.textContent?.trim());
    expect(chips).toEqual(['Refrigerant technician Type II: active']);
    expect(el.textContent).not.toContain('T2-00417'); // the screen chip never shows the certificate number
    expect(el.querySelector('[data-testid="stamp-warning"]')?.textContent).toContain('Apprentice work with no supervisor named');
    expect(stampOf(JSON.stringify(stamp))?.['as_of']).toBe('2027-04-12'); // JSON text of JSON text is read too
  });

  it('R14R6_STAMPKIND_GivenALayoutWithStampFields_WhenFormFieldsRead_ThenStampFieldsAreReadOnlyOnly', () => {
    const layout = { layoutVersion: 1, fields: [{ code: 'performer', kind: 'user_ref' }, { code: 'performer_cert', kind: 'stamp', label: 'Performer qualification' }, { code: 'supervisor_cert', kind: 'stamp' }] };
    expect(layoutFields(layout, null).map((f) => f.code)).toEqual(['performer']);
    expect(stampFieldsOf(layout)).toEqual([{ code: 'performer_cert', label: 'Performer qualification' }, { code: 'supervisor_cert', label: 'Supervisor cert' }]);
  });
});
