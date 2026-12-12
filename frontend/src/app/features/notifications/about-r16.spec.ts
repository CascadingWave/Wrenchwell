import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AboutPage } from './about';

/**
 * Run 16 R5 FX16-41 (QA, red first; spec 4.11, PD18): the About page "Release" table shows the risk text of each change. GET /about/releases is
 * unchanged (ReleaseAndClockHealth.cs:132-146 already returns each change list item with its risk key); about.ts types the item as
 * { id, summary } and prints only "id: summary". Screen contract for the Developer: the change item type gains `risk?: string | null`; each
 * change <li> keeps the text "{id}: {summary}" and, when risk is a non-empty string, adds a SECOND line in its own element inside the same
 * <li> whose text is exactly "Risk: {risk}" (English, inline string as the rest of the section); no risk element (and never "undefined",
 * "null" or a bare "Risk:") when risk is absent, null or empty. AC2 (external account): the server answers an empty release list for an
 * external account (R7External, unchanged); the page then shows "No release is recorded yet." and no risk line.
 */
async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const ABOUT = { productVersion: '0.2.0', build: 'run15', licenseeName: 'Acme Facilities', deploymentMode: 'Licensee-operated', installedAt: null, profileSource: 'running build', secretsProtectedAtRest: true };

const RISK = 'medium: only active while the pack is on; switching it changes which signing rules apply';

const TWO_CHANGES = {
  releases: [
    {
      version: '0.2.0', releasedOn: '2026-11-29', build: 'run15',
      changeList: [
        { id: 'REC-01', summary: 'Regulated electronic records pack switch with scope notice and a settings screen', risk: RISK },
        { id: 'REC-02', summary: 'Signature slots on a record type' },
        { id: 'REC-03', summary: 'Signature meaning list', risk: null },
      ],
      migrationList: [], previousVersion: '0.1.0', upgradeOutcome: 'succeeded', lastCheck: null,
    },
  ],
};

async function openAbout(body: object): Promise<{ h: RouterTestingHarness; http: HttpTestingController; el: HTMLElement }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'about', component: AboutPage }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u1', name: 'Ada Admin', email: 'ada@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: [], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/about');
  (await request(http, '/api/v1/about')).flush(ABOUT);
  (await request(http, '/api/v1/about/releases')).flush(body);
  http.match((r) => r.url === '/api/v1/diagnostics/bundles').forEach((r) => r.flush([]));
  await nav;
  await settle(h);
  return { h, http, el: h.routeNativeElement as HTMLElement };
}

/** The <li> of the Release table whose text starts with "{id}:". */
function changeItem(el: HTMLElement, id: string): HTMLLIElement {
  const section = el.querySelector('section[aria-labelledby="ab-rel"]');
  expect(section, 'the Release section is shown').not.toBeNull();
  const li = Array.from(section!.querySelectorAll('td li')).find((x) => (x.textContent ?? '').trim().startsWith(id + ':')) as HTMLLIElement | undefined;
  expect(li, `the change ${id} is listed`).toBeDefined();
  return li!;
}

/** The descendant elements of the item whose own text starts with "Risk:" (the second line). */
function riskLines(li: HTMLElement): HTMLElement[] {
  return Array.from(li.querySelectorAll<HTMLElement>('*')).filter((x) => (x.textContent ?? '').trim().startsWith('Risk:') && x.children.length === 0);
}

describe('About page release risk (Run 16 R5 FX16-41)', () => {
  it('FX16-41-AC1 shows "Risk: {risk}" as a second line of the change that carries a risk (red first: only "id: summary" today)', async () => {
    const { el } = await openAbout(TWO_CHANGES);
    const li = changeItem(el, 'REC-01');
    const text = (li.textContent ?? '').replace(/\s+/g, ' ').trim();
    expect(text).toContain('REC-01: Regulated electronic records pack switch with scope notice and a settings screen');
    const lines = riskLines(li);
    expect(lines.length, 'one risk line in its own element: ' + li.innerHTML).toBe(1);
    expect(lines[0].textContent!.replace(/\s+/g, ' ').trim()).toBe('Risk: ' + RISK);
  });

  it('FX16-41-AC1 shows no risk line, no "undefined" and no "null" for a change without risk (absent or null)', async () => {
    const { el } = await openAbout(TWO_CHANGES);
    for (const id of ['REC-02', 'REC-03']) {
      const li = changeItem(el, id);
      const text = li.textContent ?? '';
      expect(riskLines(li).length, id + ' has no risk line').toBe(0);
      expect(text).not.toContain('Risk:');
      expect(text).not.toContain('undefined');
      expect(text).not.toContain('null');
    }
    // the first change's risk line is not shared by the others (one line per change)
    expect(riskLines(changeItem(el, 'REC-01')).length).toBe(1);
  });

  it('FX16-41-AC2 an external account gets an empty release list: "No release is recorded yet." and no risk line (pin)', async () => {
    const { el } = await openAbout({ releases: [] });
    const section = el.querySelector('section[aria-labelledby="ab-rel"]');
    expect(section).not.toBeNull();
    expect(section!.textContent).toContain('No release is recorded yet.');
    expect(section!.textContent).not.toContain('Risk:');
    expect(section!.querySelectorAll('td li').length).toBe(0);
  });
});
