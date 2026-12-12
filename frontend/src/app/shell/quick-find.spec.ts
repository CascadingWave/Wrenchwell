import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { Session } from '../core/session';
import { MENU } from './menu';
import { QuickFind, SEARCH_REGISTRY } from './quick-find';

/**
 * UX1 Round A: quick find (UI Standard v2 rule 9.2; contract "shell/quick-find.ts"): a combobox with grouped results -
 * Pages (local, from MENU and account pages, filtered by permission), then the server groups in registry order (Assets,
 * Label codes); 250 ms before GET /search; under 2 characters pages only and no server call; arrow keys move
 * aria-activedescendant; Enter opens the route; Esc closes; "Nothing found. Try a different word." when empty.
 *
 * contract assumptions: QuickFind runs inside a MatDialog and closes through MatDialogRef.close() (focus return to the
 * trigger is MatDialog's restoreFocus and is not observable in this unit test); options are role="option" elements with
 * ids; an asset or label result opens /assets/<id>. Ctrl K / Meta K opening belongs to the staff shell and is left to E2E.
 */
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

const SERVER = {
  groups: [
    { key: 'assets', items: [{ kind: 'asset', id: 'a1', title: 'CWP-01 Chilled water pump', meta: 'Main Plant / Room 1' }], more: false },
    { key: 'labels', items: [{ kind: 'label', id: 'a1', title: 'AST-000123', meta: 'Asset CWP-01' }], more: false },
  ],
};

const EMPTY = { groups: [{ key: 'assets', items: [], more: false }, { key: 'labels', items: [], more: false }] };

const allItems = () => MENU.flatMap((g) => g.items);

describe('SEARCH_REGISTRY (Standard 9.2)', () => {
  it('registers assets before label codes', () => {
    expect(SEARCH_REGISTRY.length).toBeGreaterThanOrEqual(2);
    const text = JSON.stringify(SEARCH_REGISTRY);
    expect(text.indexOf('assets')).toBeGreaterThanOrEqual(0);
    expect(text.indexOf('labels')).toBeGreaterThan(text.indexOf('assets'));
  });
});

describe('QuickFind (Standard 9.2)', () => {
  let http: HttpTestingController;
  let f: ComponentFixture<QuickFind>;
  let el: HTMLElement;
  let close: ReturnType<typeof vi.fn>;
  let router: Router;

  function open(permissions: string[]): void {
    vi.useFakeTimers();
    close = vi.fn();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: MatDialogRef, useValue: { close } }, { provide: MAT_DIALOG_DATA, useValue: {} }],
    });
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: ORG, permissions, sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    f = TestBed.createComponent(QuickFind);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
  }

  afterEach(() => {
    el?.remove();
    vi.useRealTimers();
  });

  const input = () => el.querySelector('input[role="combobox"]') as HTMLInputElement;
  const options = () => [...el.querySelectorAll('[role="option"]')] as HTMLElement[];
  const searches = () => http.match((r) => r.url === '/api/v1/search');

  function type(text: string): void {
    const i = input();
    i.value = text;
    i.dispatchEvent(new Event('input', { bubbles: true }));
    f.detectChanges();
  }

  function key(k: string): void {
    input().dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true }));
    f.detectChanges();
  }

  async function answer(body: unknown): Promise<void> {
    const reqs = searches();
    expect(reqs.length).toBe(1);
    reqs[0].flush(body as object);
    await vi.advanceTimersByTimeAsync(0);
    f.detectChanges();
  }

  it('renders a labelled combobox controlling a listbox', () => {
    open(['assets.view']);
    expect(input()).not.toBeNull();
    expect(input().getAttribute('aria-controls') || input().getAttribute('aria-owns')).toBeTruthy();
    expect(el.querySelector('[role="listbox"]')).not.toBeNull();
    const labelled = input().getAttribute('aria-label') || input().getAttribute('aria-labelledby') || el.querySelector(`label[for="${input().id}"]`);
    expect(labelled).toBeTruthy();
  });

  it('waits 250 ms after typing before GET /search?q=', async () => {
    open(['assets.view']);
    type('pu');
    await vi.advanceTimersByTimeAsync(249);
    expect(searches().length).toBe(0);
    await vi.advanceTimersByTimeAsync(1);
    const reqs = searches();
    expect(reqs.length).toBe(1);
    expect(reqs[0].request.method).toBe('GET');
    expect(reqs[0].request.params.get('q')).toBe('pu');
    reqs[0].flush(SERVER);
  });

  it('typing again within 250 ms restarts the wait (one call with the last text)', async () => {
    open(['assets.view']);
    type('pu');
    await vi.advanceTimersByTimeAsync(200);
    type('pum');
    await vi.advanceTimersByTimeAsync(200);
    expect(searches().length).toBe(0);
    await vi.advanceTimersByTimeAsync(50);
    const reqs = searches();
    expect(reqs.length).toBe(1);
    expect(reqs[0].request.params.get('q')).toBe('pum');
    reqs[0].flush(SERVER);
  });

  it('fewer than 2 characters: no server call, pages only', async () => {
    open(['assets.view']);
    type('a');
    await vi.advanceTimersByTimeAsync(1000);
    expect(searches().length).toBe(0);
    type(' ');
    await vi.advanceTimersByTimeAsync(1000);
    expect(searches().length).toBe(0);
    expect(options().every((o) => !o.textContent?.includes('CWP-01'))).toBe(true);
  });

  it('groups results: Pages first, then Assets, then Label codes', async () => {
    const page = allItems().find((i) => i.permission === 'assets.view') ?? allItems()[0];
    open(['assets.view', 'transfers.view', 'labels.view']);
    const q = page.label.slice(0, Math.max(2, Math.min(5, page.label.length)));
    type(q);
    await vi.advanceTimersByTimeAsync(250);
    await answer(SERVER);
    const text = el.textContent ?? '';
    expect(text).toContain('Pages');
    expect(text).toContain('Assets');
    expect(text).toContain('Label codes');
    const opts = options().map((o) => o.textContent ?? '');
    const pageAt = opts.findIndex((t) => t.includes(page.label));
    const assetAt = opts.findIndex((t) => t.includes('CWP-01 Chilled water pump'));
    const labelAt = opts.findIndex((t) => t.includes('AST-000123'));
    expect(pageAt).toBeGreaterThanOrEqual(0);
    expect(assetAt).toBeGreaterThan(pageAt);
    expect(labelAt).toBeGreaterThan(assetAt);
    expect(opts[labelAt]).toContain('Asset CWP-01');
  });

  it('pages the person cannot open are not listed', async () => {
    const restricted = allItems().find((i) => i.permission !== '' && i.permission !== 'assets.view')!;
    open(['assets.view']);
    type(restricted.label);
    await vi.advanceTimersByTimeAsync(250);
    await answer(EMPTY);
    expect(options().some((o) => o.textContent?.includes(restricted.label))).toBe(false);
  });

  it('control: the same page is listed when the person holds its permission', async () => {
    const restricted = allItems().find((i) => i.permission !== '' && i.permission !== 'assets.view')!;
    open(['assets.view', restricted.permission]);
    type(restricted.label);
    await vi.advanceTimersByTimeAsync(250);
    await answer(EMPTY);
    expect(options().some((o) => o.textContent?.includes(restricted.label))).toBe(true);
  });

  it('ArrowDown and ArrowUp move aria-activedescendant through the options', async () => {
    open(['assets.view']);
    type('zzcw');
    await vi.advanceTimersByTimeAsync(250);
    await answer(SERVER);
    const opts = options();
    expect(opts.length).toBeGreaterThanOrEqual(2);
    for (const o of opts) expect(o.id).toBeTruthy();
    key('ArrowDown');
    expect(input().getAttribute('aria-activedescendant')).toBe(opts[0].id);
    key('ArrowDown');
    expect(input().getAttribute('aria-activedescendant')).toBe(opts[1].id);
    key('ArrowUp');
    expect(input().getAttribute('aria-activedescendant')).toBe(opts[0].id);
    expect(opts[0].getAttribute('aria-selected')).toBe('true');
  });

  it('Enter opens the active result route and closes the dialog', async () => {
    open(['assets.view']);
    const byUrl = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const nav = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    type('zzcw');
    await vi.advanceTimersByTimeAsync(250);
    await answer(SERVER);
    key('ArrowDown');
    key('Enter');
    await vi.advanceTimersByTimeAsync(0);
    const targets = [
      ...byUrl.mock.calls.map((c) => String(typeof c[0] === 'string' ? c[0] : router.serializeUrl(c[0]))),
      ...nav.mock.calls.map((c) => (c[0] as unknown[]).join('/').replace(/^\/+/, '/')),
    ];
    expect(targets).toContain('/assets/a1');
    expect(close).toHaveBeenCalled();
  });

  it('Esc closes the dialog', () => {
    open(['assets.view']);
    key('Escape');
    expect(close).toHaveBeenCalled();
  });

  it('nothing in any group: "Nothing found. Try a different word."', async () => {
    open(['assets.view']);
    type('zzqxqz');
    await vi.advanceTimersByTimeAsync(250);
    await answer(EMPTY);
    expect(options().length).toBe(0);
    expect(el.textContent).toContain('Nothing found. Try a different word.');
  });
});
