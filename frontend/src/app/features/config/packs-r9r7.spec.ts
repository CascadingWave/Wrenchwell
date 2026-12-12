import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PackSwitchesPage } from './packs';

/**
 * Run 9 R7 PEN-52 (QA, red first): the existing Packs screen (ref-plt-pack-switches) shows the switch-off refusal (409 pack_switch_blocked:
 * message, the listed blocking items with links, the count of items at sites the user cannot see) and asks the preview
 * (GET /api/v1/packs/{id}/switch-blockers) before switching off. Screen contract (stated for the Developer; no new screen, list/detail pattern,
 * strings in the lazy config strings): after "Turn pack off" the screen requests the preview; with no blockers the reason dialog opens as before;
 * a 409 answer renders, inside the pack's section, an element [data-testid="switch-blockers"] holding the message and one link (a) per listed
 * item whose text carries the item label. Contract: backend R7Support.cs T7.
 */
async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const PACKS = [
  { packId: 'p-safety', code: 'safety', name: 'Safety', organizationState: 'on', organizationReason: 'pilot', changedAt: '2027-01-04T15:00:00Z', changedByName: 'Ada Admin', hasContent: true,
    sites: [{ siteId: 's1', siteName: 'Plant 1', override: null, effective: true }] },
];

const MESSAGE = 'Cannot switch off Safety: 2 open permits, 1 open hold. Close or reassign them first. 2 more at sites you cannot see';
const BLOCKED = {
  type: 'urn:wrenchwell:problem:conflict', title: 'Conflict', status: 409, detail: MESSAGE, code: 'pack_switch_blocked', message: MESSAGE,
  counts: { open_permit: 2, open_regulated_clock: 0, pending_signature: 0, open_hold: 1 }, truncated: false,
  items: [
    { kind: 'open_permit', recordType: 'work_order_permit', recordId: 'pm-1', label: 'LOTO-101 Pump P-7', siteId: 's1', since: '2027-05-01T13:00:00Z' },
    { kind: 'open_permit', recordType: 'work_order_permit', recordId: 'pm-2', label: 'LOTO-102 Pump P-7', siteId: 's1', since: '2027-05-02T13:00:00Z' },
  ],
};

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function open(): Promise<{ h: RouterTestingHarness; http: HttpTestingController; el: HTMLElement }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/packs', component: PackSwitchesPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['configuration.view', 'configuration.edit']);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/admin/packs');
  (await request(http, '/api/v1/packs/switches')).flush(PACKS);
  await nav;
  await settle(h);
  return { h, http, el: h.routeNativeElement as HTMLElement };
}

function button(root: ParentNode, text: string): HTMLButtonElement {
  return [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement;
}

describe('PEN-52 pack switch-off block on the Packs screen', () => {
  it('PEN52_GivenTurnOff_WhenClicked_ThenPreviewRequestedBeforeTheReasonDialog', async () => {
    const { h, http, el } = await open();
    button(el, 'Turn pack off').click();
    await settle(h);
    (await request(http, '/api/v1/packs/p-safety/switch-blockers')).flush({ message: null, counts: { open_permit: 0, open_regulated_clock: 0, pending_signature: 0, open_hold: 0 }, items: [], truncated: false });
    await settle(h);
    const dialog = document.querySelector('ww-confirm') as HTMLElement;
    expect(dialog, 'the reason dialog opens when nothing blocks').toBeTruthy();
    http.expectNone((r) => r.method === 'POST');
  });

  it('PEN52_AC1_GivenBlockedSwitchOff_When409_ThenMessageItemsWithLinksAndHiddenCountShown', async () => {
    const { h, http, el } = await open();
    button(el, 'Turn pack off').click();
    await settle(h);
    const preview = http.match((r) => r.url === '/api/v1/packs/p-safety/switch-blockers');
    preview.forEach((p) => p.flush({ message: null, counts: { open_permit: 0, open_regulated_clock: 0, pending_signature: 0, open_hold: 0 }, items: [], truncated: false }));
    await settle(h);
    const dialog = document.querySelector('ww-confirm') as HTMLElement;
    const reason = dialog.querySelector('textarea') as HTMLTextAreaElement;
    reason.value = 'pilot ended';
    reason.dispatchEvent(new Event('input'));
    await settle(h);
    button(dialog, 'Turn pack off').click();
    await settle(h);
    (await request(http, '/api/v1/packs/p-safety/switch', 'POST')).flush(BLOCKED, { status: 409, statusText: 'Conflict' });
    await settle(h);
    const block = el.querySelector('[data-pack="safety"] [data-testid="switch-blockers"]') as HTMLElement;
    expect(block, 'the refusal is shown inside the pack section').toBeTruthy();
    expect(block.textContent).toContain('Cannot switch off Safety: 2 open permits, 1 open hold. Close or reassign them first.');
    expect(block.textContent).toContain('2 more at sites you cannot see');
    const links = [...block.querySelectorAll('a')];
    expect(links.length).toBe(2);
    expect(links.map((a) => a.textContent ?? '').join(' ')).toContain('LOTO-101 Pump P-7');
    expect(links.map((a) => a.textContent ?? '').join(' ')).toContain('LOTO-102 Pump P-7');
    expect(el.textContent).not.toContain('Something went wrong');
  });
});
