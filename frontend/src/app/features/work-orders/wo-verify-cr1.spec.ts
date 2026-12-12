import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { Api, ApiError, Problem } from '../../core/api';
import { Session } from '../../core/session';
import { OpApi } from './op-api';
import { WorkOrderVerifyPage } from './wo-verify';

/**
 * Run 13 Gate 4, Developer self-review round 1, CR1-3 (red first): verify-and-close and remote verify carry the warn-mode
 * overdueRegulatedReason (FLT-42). The reason field is not shown until the server answers 409 overdue_regulated_reason_required; then the
 * field (#vf-od) is shown with the server's sentence, an empty reason is refused locally (no post), and the next verify sends the reason
 * in the body. Pattern: TestBed with Api, OpApi and Session faked one level up (gate4-security.spec.ts).
 */
const REASON = 'Inspection booked 2027-12-22 at Pelican Truck Repair';
const DETAIL = 'Regulated items are overdue (Periodic inspection due 2027-12-15). Give the reason for the return (10 to 1000 characters).';

async function settle(h: { detectChanges(): void }, rounds = 10): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const routes: Record<string, unknown> = {
  '/work-orders/wo-1': { id: 'wo-1', number: 'WO-0001', title: 'Air system repair', status: 'completed', rowVersion: 7, siteTimeZone: 'UTC', assets: [] },
  '/work-orders/wo-1/closeout': {
    current: { id: 'r1', roundNo: 1, state: 'awaiting_verification' }, mayVerify: true, mayVerifyRemote: true,
    openEpisodes: [{ assetId: 'a1', assetName: 'TRK-101', open: true, thisOrder: true }], overdueRegulatedPm: 'Periodic inspection due 2027-12-15',
  },
};

const reasonRequired = () => new ApiError(409, { type: 'about:blank', title: 'Conflict', status: 409, detail: DETAIL, code: 'overdue_regulated_reason_required' } as Problem,
  { code: 'overdue_regulated_reason_required', detail: DETAIL });

describe('CR1-3 verify with the overdue regulated reason (FLT-42 warn mode)', () => {
  let post: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    post = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'wo-1' }) } } },
        { provide: Session, useValue: { can: () => true } },
        { provide: OpApi, useValue: { post } },
        {
          provide: Api,
          useValue: {
            get: async (path: string): Promise<unknown> => {
              if (path in routes) return routes[path];
              throw new ApiError(404, null, null);
            },
          },
        },
      ],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  const factors = { credential: 'pw', pin: null, secondFactor: null, meaning: 'Verified' } as never;

  it('shows no reason field until the server asks for one', async () => {
    const f = TestBed.createComponent(WorkOrderVerifyPage);
    await settle(f);
    expect((f.nativeElement as HTMLElement).querySelector('#vf-od')).toBeNull();
  });

  it('asks for the reason after the 409, refuses an empty one locally, then sends it with the verify', async () => {
    post.mockRejectedValueOnce(reasonRequired()).mockResolvedValueOnce({});
    const f = TestBed.createComponent(WorkOrderVerifyPage);
    await settle(f);
    const page = f.componentInstance;

    page.sigFor.set('verify');
    page.signed(factors);
    await settle(f);
    const root = f.nativeElement as HTMLElement;
    const field = root.querySelector<HTMLTextAreaElement>('#vf-od');
    expect(field).not.toBeNull();
    expect(root.textContent ?? '').toContain(DETAIL);
    expect(post).toHaveBeenCalledTimes(1);
    expect((post.mock.calls[0][1] as Record<string, unknown>)['overdueRegulatedReason']).toBeUndefined();

    page.sigFor.set('verify');
    page.signed(factors);
    await settle(f);
    expect(post).toHaveBeenCalledTimes(1); // an empty reason is not sent
    expect(root.querySelector('#vf-od-e')).not.toBeNull();

    field!.value = `  ${REASON}  `;
    field!.dispatchEvent(new Event('input'));
    page.sigFor.set('verify');
    page.signed(factors);
    await settle(f);
    expect(post).toHaveBeenCalledTimes(2);
    expect(post.mock.calls[1][0]).toBe('/work-orders/wo-1/verify');
    expect((post.mock.calls[1][1] as Record<string, unknown>)['overdueRegulatedReason']).toBe(REASON);
  });

  it('sends the reason with a remote verification once asked', async () => {
    post.mockRejectedValueOnce(reasonRequired()).mockResolvedValueOnce({});
    const f = TestBed.createComponent(WorkOrderVerifyPage);
    await settle(f);
    const page = f.componentInstance;
    page.method.set('phone');
    page.at.set('2027-12-20T10:00');
    page.remoteReason.set('One-person night shift; the on-call supervisor reviewed by phone');

    page.sigFor.set('remote');
    page.signed(factors);
    await settle(f);
    (page as unknown as { overdueReason: { set(v: string): void } }).overdueReason.set(REASON);
    page.sigFor.set('remote');
    page.signed(factors);
    await settle(f);
    expect(post).toHaveBeenCalledTimes(2);
    expect(post.mock.calls[1][0]).toBe('/work-orders/wo-1/verify-remote');
    expect((post.mock.calls[1][1] as Record<string, unknown>)['overdueRegulatedReason']).toBe(REASON);
  });
});
