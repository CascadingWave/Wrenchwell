import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { Toast } from './toast';
import { BellPanel } from './bell-panel';

/**
 * UX1 Round A: the notification bell panel (UI Standard v2 rules 9.8 and 9.10; contract "shell/bell-panel.ts"): the
 * accessible name carries the unread count ("Notifications, 3 unread"), the badge is hidden at zero; the panel lists the
 * latest notifications (GET /notifications?pageSize=8), "Mark all read" posts read-all and offers Undo through the toast
 * (POST /notifications/unread with the returned ids), links to the full inbox, says "No notifications" when empty, and
 * closes on Esc or a click outside with focus back on the bell.
 *
 * contract assumption: the unread count comes from the existing GET /notifications/unread-count ({ unread }).
 */
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function item(id: string, subject: string, readAt: string | null = null) {
  return {
    id, typeCode: 'transfer_requested', typeName: 'Asset transfer requested', subject, body: 'A transfer is waiting.', subjectRecordType: null,
    subjectRecordId: null, createdAt: '2026-11-01T12:30:00Z', readAt, acknowledgedAt: null, acknowledgedByName: null, emergency: false, requiresAcknowledgement: false,
  };
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
}

describe('BellPanel (Standard 9.8)', () => {
  let http: HttpTestingController;
  let f: ComponentFixture<BellPanel>;
  let el: HTMLElement;
  let toast: { show: ReturnType<typeof vi.fn> };

  async function render(unread: number): Promise<void> {
    toast = { show: vi.fn() };
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: Toast, useValue: toast }] });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: ORG, permissions: [], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    f = TestBed.createComponent(BellPanel);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
    (await request(http, '/api/v1/notifications/unread-count')).flush({ unread });
    await settle();
    f.detectChanges();
  }

  afterEach(() => el?.remove());

  const bell = () => [...el.querySelectorAll('button')].find((b) => (b.getAttribute('aria-label') ?? '').startsWith('Notifications')) as HTMLButtonElement;
  const byText = (text: string) => [...el.querySelectorAll('button, a')].find((b) => b.textContent?.trim() === text) as HTMLElement | undefined;

  async function openPanel(items: unknown[], unread = items.length): Promise<void> {
    bell().click();
    f.detectChanges();
    const list = await request(http, '/api/v1/notifications');
    expect(list.request.params.get('pageSize')).toBe('8');
    list.flush({ items, total: items.length, pageNumber: 1, pageSize: 8, unread });
    await settle();
    f.detectChanges();
  }

  it('names the bell "Notifications, 3 unread" and shows the count badge', async () => {
    await render(3);
    expect(bell().getAttribute('aria-label')).toBe('Notifications, 3 unread');
    expect(bell().textContent).toContain('3');
  });

  it('at zero the name is "Notifications" and no badge is shown', async () => {
    await render(0);
    expect(bell().getAttribute('aria-label')).toBe('Notifications');
    expect(/\d/.test(bell().textContent ?? '')).toBe(false);
  });

  it('opens a panel listing the latest notifications, with Mark all read and a link to the full inbox', async () => {
    await render(2);
    await openPanel([item('n1', 'Transfer awaiting approval'), item('n2', 'Import finished: IMP-1')]);
    expect(bell().getAttribute('aria-expanded')).toBe('true');
    expect(el.textContent).toContain('Transfer awaiting approval');
    expect(el.textContent).toContain('Import finished: IMP-1');
    expect(byText('Mark all read')).toBeTruthy();
    const inbox = byText('Open the full inbox') as HTMLAnchorElement;
    expect(inbox.getAttribute('href')).toBe('/notifications');
  });

  it('empty state: "No notifications"', async () => {
    await render(0);
    await openPanel([], 0);
    expect(el.textContent).toContain('No notifications');
  });

  it('Mark all read posts read-all, toasts with Undo, and Undo posts unread with the returned ids', async () => {
    await render(2);
    await openPanel([item('n1', 'One'), item('n2', 'Two')]);
    (byText('Mark all read') as HTMLButtonElement).click();
    (await request(http, '/api/v1/notifications/read-all', 'POST')).flush({ marked: 2, ids: ['n1', 'n2'] });
    await settle();
    f.detectChanges();
    for (const r of http.match((x) => x.url === '/api/v1/notifications/unread-count')) r.flush({ unread: 0 });
    for (const r of http.match((x) => x.url === '/api/v1/notifications' && x.method === 'GET')) r.flush({ items: [item('n1', 'One', 'x'), item('n2', 'Two', 'x')], total: 2, pageNumber: 1, pageSize: 8, unread: 0 });
    await settle();
    f.detectChanges();
    // contract assumption: the count follows Mark all read and its Undo (refetched or updated locally)
    expect(bell().getAttribute('aria-label')).toBe('Notifications');

    expect(toast.show).toHaveBeenCalledTimes(1);
    const [message, undo] = toast.show.mock.calls[0] as [string, () => void | Promise<void>];
    expect(message).toContain('Marked 2 notifications as read.');
    expect(typeof undo).toBe('function');
    const undone = undo();
    const restore = await request(http, '/api/v1/notifications/unread', 'POST');
    expect(restore.request.body).toEqual({ ids: ['n1', 'n2'] });
    restore.flush({ restored: 2 });
    await undone;
    await settle();
    for (const r of http.match((x) => x.url === '/api/v1/notifications/unread-count')) r.flush({ unread: 2 });
    await settle();
    f.detectChanges();
    expect(bell().getAttribute('aria-label')).toBe('Notifications, 2 unread');
  });

  it('Esc closes the panel and returns focus to the bell', async () => {
    await render(1);
    await openPanel([item('n1', 'One')]);
    const inside = byText('Mark all read')!;
    inside.focus();
    inside.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    f.detectChanges();
    await settle();
    expect(byText('Mark all read')).toBeUndefined();
    expect(bell().getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(bell());
  });

  it('a click outside closes the panel', async () => {
    await render(1);
    await openPanel([item('n1', 'One')]);
    const outside = document.createElement('button');
    document.body.appendChild(outside);
    outside.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    outside.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
    f.detectChanges();
    await settle();
    expect(byText('Mark all read')).toBeUndefined();
    outside.remove();
  });
});
