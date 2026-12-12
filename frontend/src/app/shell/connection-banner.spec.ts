import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Me, Session } from '../core/session';
import { AppDialog, LeaveChoice } from './app-dialog';
import { ConnectionBanner } from './connection-banner';
import { RestoreForm } from './restore-form';

/**
 * Run 3 R7b, MOB-25 (contract F135; QA, red first): the shell's connection banner. Offline (navigator.onLine false, the window
 * "offline" event) it says "You are offline - changes will be kept here and sent when you reconnect" only where a form of the page
 * actually keeps the draft (a form opted in to restore, form[wwRestore]); elsewhere it says "You are offline". Online again
 * ("online" event) it goes. It is announced politely (role="status"). No service worker (structural test).
 * RED BY COMPILE until shell/connection-banner.ts exports the standalone component ConnectionBanner (Developer creates the stub
 * first; if the Developer names it otherwise, this import is the only line to change, disclosed).
 * Not covered here: the failed-request detection half of F135 (covered by the E2E offline closeout, run3-r7b.spec.ts).
 */
@Component({
  imports: [RestoreForm],
  template: `<form wwRestore data-ww-form="r7b-banner-f"><input name="note" value=""></form>`,
})
class KeepsDraft {}

@Component({ template: `<form data-ww-form="r7b-plain-f"><input name="note" value=""></form>` })
class NoDraft {}

const LONG = 'You are offline - changes will be kept here and sent when you reconnect';
const SHORT = 'You are offline';

const me = (): Me => ({
  user: { id: 'u1', name: 'Toni Tech', email: 'ops@x.test' },
  organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: [], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

async function settle(...hs: { detectChanges(): void }[]): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    hs.forEach((h) => h.detectChanges());
  }
}

describe('connection banner (Run 3 R7b, MOB-25, F135)', () => {
  let app: HTMLElement;
  let main: HTMLElement;
  let online = true;

  beforeEach(() => {
    online = true;
    Object.defineProperty(navigator, 'onLine', { configurable: true, get: () => online });
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }],
    });
    TestBed.inject(Session).me.set(me());
    app = document.createElement('div');
    app.className = 'ww-app';
    main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
  });

  afterEach(() => {
    app.remove();
    delete (navigator as unknown as Record<string, unknown>)['onLine'];
    sessionStorage.clear();
  });

  async function page(form: typeof KeepsDraft | typeof NoDraft) {
    const banner = TestBed.createComponent(ConnectionBanner);
    app.insertBefore(banner.nativeElement, main);
    const content = TestBed.createComponent(form);
    main.appendChild(content.nativeElement);
    banner.detectChanges();
    content.detectChanges();
    await settle(banner, content);
    return { banner, content, text: () => ((banner.nativeElement as HTMLElement).textContent ?? '').replace(/\s+/g, ' ').trim() };
  }

  async function goOffline(...hs: { detectChanges(): void }[]): Promise<void> {
    online = false;
    window.dispatchEvent(new Event('offline'));
    await settle(...hs);
  }

  async function goOnline(...hs: { detectChanges(): void }[]): Promise<void> {
    online = true;
    window.dispatchEvent(new Event('online'));
    await settle(...hs);
  }

  it('MOB25_F135_GivenOnline_WhenRendered_ThenNoOfflineText', async () => {
    const p = await page(KeepsDraft);
    expect(p.text()).not.toContain(SHORT);
  });

  it('MOB25_F135_GivenFormThatKeepsTheDraft_WhenOffline_ThenKeptHereTextAnnounced', async () => {
    const p = await page(KeepsDraft);
    await goOffline(p.banner, p.content);
    expect(p.text()).toContain(LONG);
    const status = (p.banner.nativeElement as HTMLElement).querySelector('[role="status"], [aria-live]');
    expect(status, 'announced politely').not.toBeNull();
  });

  it('MOB25_F135_GivenPageWithoutDraftForm_WhenOffline_ThenPlainOfflineTextOnly', async () => {
    const p = await page(NoDraft);
    await goOffline(p.banner, p.content);
    expect(p.text()).toContain(SHORT);
    expect(p.text()).not.toContain('kept here');
    expect(p.text()).not.toContain('sent when you reconnect');
  });

  it('MOB25_F135_GivenOfflineBanner_WhenBackOnline_ThenBannerGone', async () => {
    const p = await page(KeepsDraft);
    await goOffline(p.banner, p.content);
    expect(p.text()).toContain(SHORT);
    await goOnline(p.banner, p.content);
    expect(p.text()).not.toContain(SHORT);
  });

  it('MOB25_F135_GivenAlreadyOfflineWhenOpened_WhenRendered_ThenBannerShown', async () => {
    online = false;
    const p = await page(NoDraft);
    expect(p.text()).toContain(SHORT);
  });
});
