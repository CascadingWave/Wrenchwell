import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { WorkOrderView } from './models';
import { AddendumView, addendumLine } from './models-r6b';
import { OpApi } from './op-api';
import { WoFiles } from './wo-files';
import { WoSealed } from './wo-sealed';

/**
 * Run 3 Gate 4 security fixes, frontend half (QA, red first). Contract: Runs/Run3/work/dev_scratch/briefs/G4_fix_contract.md.
 *   CSE-1 (F143): each order file of GET /work-orders/{id}/attachments carries a server-computed `held` (bool) and `previewable` (bool).
 *     A held file shows "Waiting for the safety check" and has no download link and no preview, whatever its content type (the client
 *     never decides from the type). A file that is not held keeps its download link.
 *   CSE-11 (F153): each addendum and correction request carries a server-computed `valuesHidden` (bool). When true the screen shows no
 *     old/new (addendum) and no requested/original (correction request) value, even if one were present in the payload: the client
 *     renders from the flag, never from the presence of a value or from its own permission check. When false the values show as today.
 * Pattern: TestBed with Api, OpApi and Session faked one level up (mob25-ac1-r7b.spec.ts). QA assumption: no new wording is fixed for
 * the hidden values, so only their absence is asserted.
 */
const HELD = 'Waiting for the safety check';

async function settle(h: { detectChanges(): void }, rounds = 10): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function fakeApi(routes: Record<string, unknown>) {
  return {
    get: async (path: string): Promise<unknown> => {
      if (path in routes) return routes[path];
      throw new ApiError(404, null, null);
    },
  };
}

const order = (status: string): WorkOrderView =>
  ({ id: 'wo-1', number: 'WO-0001', title: 'Replace seal on transfer pump 2', status, rowVersion: 3, siteTimeZone: 'UTC', assets: [] }) as unknown as WorkOrderView;

describe('CSE-1 held files on the order (F143)', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: Api,
          useValue: fakeApi({
            '/work-orders/wo-1/attachments': {
              items: [
                { id: 'att-held', fileId: 'f-held', fileName: 'photo1.jpg', contentType: 'image/jpeg', label: 'none', photo: true, held: true, previewable: false },
                { id: 'att-clean', fileId: 'f-clean', fileName: 'nameplate.jpg', contentType: 'image/jpeg', label: 'after', photo: true, held: false, previewable: true },
              ],
            },
          }),
        },
        { provide: OpApi, useValue: {} },
      ],
    });
  });

  it('shows a held file as waiting for the safety check, without a download link or a preview', async () => {
    const f = TestBed.createComponent(WoFiles);
    f.componentRef.setInput('view', order('in_progress'));
    f.componentRef.setInput('mode', 'detail');
    await settle(f);
    const root = f.nativeElement as HTMLElement;
    const items = Array.from(root.querySelectorAll('li'));
    expect(items.length).toBe(2);

    const held = items[0];
    expect(held.textContent ?? '').toContain(HELD);
    expect(held.querySelector('a')).toBeNull();
    expect(held.querySelector('img')).toBeNull();
    expect(root.innerHTML).not.toContain('/attachments/att-held/content');
  });

  it('keeps the download link of a file that is not held', async () => {
    const f = TestBed.createComponent(WoFiles);
    f.componentRef.setInput('view', order('in_progress'));
    f.componentRef.setInput('mode', 'detail');
    await settle(f);
    const items = Array.from((f.nativeElement as HTMLElement).querySelectorAll('li'));

    const clean = items[1];
    expect(clean.textContent ?? '').not.toContain(HELD);
    expect(clean.querySelector('a')?.getAttribute('href') ?? '').toContain('/attachments/att-clean/content');
  });
});

describe('CSE-11 values hidden on addenda and correction requests (F153)', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: Session, useValue: { can: () => false } },
        { provide: OpApi, useValue: {} },
        {
          provide: Api,
          useValue: fakeApi({
            '/work-orders/wo-1/addenda': {
              items: [
                { id: 'ad1', seq: 1, reason: 'Estimate keyed wrong', targetKind: 'field', fieldName: 'estimatedCost', oldValue: '100.00', newValue: '1234.50', valuesHidden: true,
                  createdByName: 'Ada Admin', recordedAt: '2026-11-03T10:00:00Z', attachments: [] },
                { id: 'ad2', seq: 2, reason: 'Title typo', targetKind: 'field', fieldName: 'title', oldValue: 'Pump', newValue: 'Pump two', valuesHidden: false,
                  createdByName: 'Ada Admin', recordedAt: '2026-11-03T11:00:00Z', attachments: [] },
              ],
            },
            '/work-orders/wo-1/correction-requests': {
              items: [
                { id: 'cr1', status: 'requested', targetKind: 'field', reason: 'The estimate looks wrong', requestedValue: '999.75', originalValue: '100.00', valuesHidden: true,
                  requestedByName: 'Theo Tech', recordedAt: '2026-11-03T12:00:00Z' },
                { id: 'cr2', status: 'requested', targetKind: 'field', reason: 'Title still wrong', requestedValue: 'Pump three', originalValue: 'Pump two', valuesHidden: false,
                  requestedByName: 'Theo Tech', recordedAt: '2026-11-03T13:00:00Z' },
              ],
            },
            '/work-orders/wo-1/follow-ups': { items: [] },
          }),
        },
      ],
    });
  });

  it('shows no cost value of a row whose values are hidden, and the values of the other rows', async () => {
    const f = TestBed.createComponent(WoSealed);
    f.componentRef.setInput('view', order('completed'));
    await settle(f);
    const text = (f.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('Estimate keyed wrong'); // the hidden row is still listed
    expect(text).toContain('The estimate looks wrong');
    expect(text).not.toContain('1234.50');
    expect(text).not.toContain('999.75');
    expect(text).not.toContain('100.00');
    expect(text).toContain('Pump two'); // control: valuesHidden false
    expect(text).toContain('Pump three');
  });

  it('builds the addendum line without values when the server hides them', () => {
    const hidden: AddendumView & { valuesHidden: boolean } = {
      id: 'ad1', seq: 1, reason: 'Estimate keyed wrong', fieldName: 'estimatedCost', oldValue: '100.00', newValue: '1234.50', createdByName: 'Ada Admin',
      recordedAt: '2026-11-03T10:00:00Z', valuesHidden: true,
    };
    const line = addendumLine(hidden);
    expect(line).toContain('Addendum 1');
    expect(line).not.toContain('1234.50');
    expect(line).not.toContain('100.00');
    expect(line).not.toMatch(/undefined|null/);
  });
});
