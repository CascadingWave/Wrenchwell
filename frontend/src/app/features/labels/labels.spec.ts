import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { lbl } from '../../core/strings/labels';
import { AssetLabelsSection } from './asset-labels';
import { BadgeAdminSection } from './badge-admin';
import { BadgeMemory, BadgeSignInPage } from './badge';
import { LabelPrintPage } from './label-print';
import { BadgeIssued, LabelCandidates, LabelFormat, badgeHtml, deviceId, esc, isBadgePayload, labelCode, svgDataUri } from './models';
import { QR_FIXTURES } from './qr-fixtures';
import { ScanPage } from './scan';
import { cameraBlocker, cameraErrorState, decodeFrame, nativeDetector } from './scanner';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'planner@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => (r.urlWithParams === url || r.url === url) && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

@Component({ selector: 'ww-stub', template: '<p>asset page</p>' })
class Stub {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'assets/labels', component: LabelPrintPage },
      { path: 'assets/scan', component: ScanPage },
      { path: 'a/:code', component: ScanPage },
      { path: 'badge', component: BadgeSignInPage },
      { path: 'assets/:id', component: Stub },
      { path: 'sign-in', component: Stub },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

/** Renders a module matrix as an RGBA image: scale pixels per module and a 4-module white quiet zone. */
function image(rows: string[], scale = 4): { data: Uint8ClampedArray; size: number } {
  const n = rows.length;
  const size = (n + 8) * scale;
  const data = new Uint8ClampedArray(size * size * 4).fill(255);
  for (let y = 0; y < n; y++) {
    for (let x = 0; x < n; x++) {
      if (rows[y][x] !== '1') continue;
      for (let dy = 0; dy < scale; dy++) {
        for (let dx = 0; dx < scale; dx++) {
          const i = (((y + 4) * scale + dy) * size + (x + 4) * scale + dx) * 4;
          data[i] = data[i + 1] = data[i + 2] = 0;
        }
      }
    }
  }
  return { data, size };
}

describe('label and scan helpers (AST-24)', () => {
  it('a label URL, a bare code and a typed tag give the code; a foreign URL gives nothing', () => {
    expect(labelCode('https://cmms.example.test/a/A00042')).toBe('A00042');
    expect(labelCode('  A00042 ')).toBe('A00042');
    expect(labelCode('P-101')).toBe('P-101');
    expect(labelCode('https://elsewhere.example/x')).toBeNull();
    expect(labelCode('')).toBeNull();
    expect(isBadgePayload('WWB:ABCDE')).toBe(true);
    expect(isBadgePayload('A00042')).toBe(false);
  });

  it('server SVG becomes an image data URI; badge print text is escaped', () => {
    expect(atob(svgDataUri('<svg/>').split(',')[1])).toBe('<svg/>');
    expect(esc('<b>"x"</b>')).toBe('&lt;b&gt;&quot;x&quot;&lt;/b&gt;');
    const issued: BadgeIssued = { id: 'b1', code: 'ABCDE-FGHJK-MNPQR-STVWX', qrPayload: 'WWB:x', qrSvg: '<svg></svg>', issuedAt: '', userName: 'Dana <script>', organizationName: 'Acme' };
    const html = badgeHtml(issued);
    expect(html).toContain('Dana &lt;script&gt;');
    expect(html).not.toContain('<script>');
  });

  it('the device id is random and kept on this browser', () => {
    const store = new Map<string, string>();
    const storage = { getItem: (k: string) => store.get(k) ?? null, setItem: (k: string, v: string) => void store.set(k, v) } as unknown as Storage;
    const id = deviceId(storage);
    expect(id).toMatch(/^web-/);
    expect(deviceId(storage)).toBe(id);
  });
});

describe('scanning decode path (scanning-verification.md)', () => {
  it.each(QR_FIXTURES.map((f) => [f.payload, f]))('jsQR (bundled fallback) decodes the server-rendered QR for %s', async (_p, f) => {
    const { data, size } = image(f.rows);
    expect(await decodeFrame(data, size, size)).toBe(f.payload);
  });

  it('a blank frame decodes to nothing (no false read)', async () => {
    const size = 120;
    expect(await decodeFrame(new Uint8ClampedArray(size * size * 4).fill(255), size, size)).toBeNull();
  });

  it('camera availability: an http page or a browser without the camera API offers the typed code; refusals map to denied', () => {
    expect(cameraBlocker({ isSecureContext: false, navigator: {} } as unknown as Window)).toBe('insecure');
    expect(cameraBlocker({ isSecureContext: true, navigator: {} } as unknown as Window)).toBe('no-api');
    expect(cameraBlocker({ isSecureContext: true, navigator: { mediaDevices: { getUserMedia: () => null } } } as unknown as Window)).toBeNull();
    expect(cameraErrorState({ name: 'NotAllowedError' })).toBe('denied');
    expect(cameraErrorState({ name: 'NotFoundError' })).toBe('unavailable');
  });

  it('the native BarcodeDetector is used for QR and Code 128 where the browser has it, otherwise the bundled decoder', async () => {
    expect(await nativeDetector({} as Window)).toBeNull();
    let formats: string[] = [];
    class FakeDetector {
      static getSupportedFormats = async () => ['qr_code', 'code_128', 'ean_13'];
      constructor(o: { formats: string[] }) { formats = o.formats; }
      detect = async () => [];
    }
    expect(await nativeDetector({ BarcodeDetector: FakeDetector } as unknown as Window)).not.toBeNull();
    expect(formats).toEqual(['qr_code', 'code_128']);
  });
});

describe('scr-ast-scan (AST-04 S5/S6, AST-24 S4/S6)', () => {
  it('without a secure camera the reason is shown and the typed code opens the asset in one step', async () => {
    const http = bed();
    signInAs(['assets.view']);
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/assets/scan');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain(lbl.scan.camUnavailableTitle);
    expect(el.querySelector('label[for="scan-code"]')?.textContent).toContain(lbl.scan.typed);
    type(el, '#scan-code', 'A00042');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/scan/resolve?code=A00042')).flush({ assetId: 'a1', shortCode: 'A00042', tag: 'P-102', name: 'Pump', status: 'in_service', locationPath: 'North / Room', matchedBy: 'short_code', reprintRecommended: true });
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/assets/a1');
  });

  it("another organization's code is 'not found in your organization' and nothing of it is shown", async () => {
    const http = bed();
    signInAs(['assets.view']);
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/assets/scan');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#scan-code', 'B-SECRET');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/scan/resolve?code=B-SECRET')).flush({ type: 'urn:wrenchwell:problem:not-found', title: 'Not found', status: 404, detail: 'The record was not found.' }, { status: 404, statusText: 'Not Found' });
    await settle(h);
    expect(el.querySelector('[role="alert"] h2')?.textContent).toBe(lbl.scan.notFoundTitle);
    expect(TestBed.inject(Router).url).toBe('/assets/scan');
  });

  it('an empty typed code is refused at the field; /a/:code resolves straight away', async () => {
    const http = bed();
    signInAs(['assets.view']);
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/assets/scan');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#scan-code-e')?.textContent).toBe(lbl.scan.emptyCode);
    http.expectNone((r) => r.url.includes('/scan/resolve'));

    const nav = h.navigateByUrl('/a/A00007');
    (await request(http, '/api/v1/scan/resolve?code=A00007')).flush({ assetId: 'a7', shortCode: 'A00007', tag: 'T7', name: 'Seven', status: 'retired', locationPath: 'x', matchedBy: 'short_code', reprintRecommended: false });
    await nav;
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/assets/a7');
  });
});

const FORMATS: LabelFormat[] = [
  { id: 'f-sheet', name: 'Sheet A4 2 x 7 (99.1 x 38.1 mm)', kind: 'sheet', pageWidthMm: 210, pageHeightMm: 297, gridColumns: 2, gridRows: 7, codeKind: 'qr',
    fieldsPrinted: ['code', 'tag', 'name', 'location', 'licensee_name'], labelWidthMm: 99.1, labelHeightMm: 38.1, qrErrorCorrection: 'Q', quietZoneModules: 4, active: true },
  { id: 'f-zpl', name: 'Label printer 50 x 25 mm (QR)', kind: 'label_printer', pageWidthMm: 50, pageHeightMm: 25, gridColumns: null, gridRows: null, codeKind: 'qr',
    fieldsPrinted: ['code'], labelWidthMm: 50, labelHeightMm: 25, qrErrorCorrection: 'M', quietZoneModules: 4, active: true },
];

const CANDIDATES: LabelCandidates = {
  total: 2, truncated: false,
  items: [
    { assetId: 'a1', shortCode: 'K7Q2M9', tag: 'AST-000142', name: 'Transfer pump 2', locationPath: 'Northgate / Line 1', status: 'in_service', lastPrintedTag: 'P-2', lastPrintedAt: '2026-05-03T14:20:00Z', reprintRecommended: true },
    { assetId: 'a2', shortCode: 'M3R8T1', tag: 'AST-000150', name: 'Coolant pump A', locationPath: 'Northgate / Line 2', status: 'in_service', lastPrintedTag: null, lastPrintedAt: null, reprintRecommended: false },
  ],
};

describe('scr-ast-label-print (AST-24 S1/S2)', () => {
  async function open(permissions: string[]) {
    const http = bed();
    signInAs(permissions);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/labels?assetIds=a1,a2');
    (await request(http, '/api/v1/labels/formats')).flush(FORMATS);
    (await request(http, '/api/v1/labels/candidates?assetIds=a1,a2&includeBelow=true')).flush(CANDIDATES);
    (await request(http, '/api/v1/labels/records?assetIds=a1,a2')).flush([]);
    await nav;
    await settle(h);
    return { http, h, el: h.routeNativeElement as HTMLElement };
  }

  it('lists the selection with the last printed tag and reprint recommended; a reprint is needed for a printed asset', async () => {
    const { el } = await open(['labels.view', 'labels.create', 'assets.view']);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => r.textContent);
    expect(rows[0]).toContain('AST-000142');
    expect(rows[0]).toContain(lbl.print.reprintRecommended);
    const print = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === lbl.print.printBtn) as HTMLButtonElement;
    expect(print.disabled).toBe(true);
    expect(el.querySelector('#print-why')?.textContent).toContain('1 selected assets already have printed labels');
  });

  it('preview shows each label with its code, tag, name, location and licensee; Print sends the selection and writes records', async () => {
    const { http, h, el } = await open(['labels.view', 'labels.create', 'assets.view']);
    (el.querySelector('input[aria-label="Select AST-000142"]') as HTMLInputElement).click();
    await settle(h);
    [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === lbl.print.previewBtn)!.click();
    const pv = await request(http, '/api/v1/labels/preview', 'POST');
    expect(pv.request.body).toEqual({ selection: { assetIds: ['a2'] }, formatId: 'f-sheet' });
    pv.flush({ format: FORMATS[0], branding: { licenseeName: 'Acme Manufacturing', logoDataUri: null },
      labels: [{ assetId: 'a2', shortCode: 'M3R8T1', tag: 'AST-000150', name: 'Coolant pump A', locationPath: 'Northgate / Line 2', payload: 'M3R8T1', codeSvg: '<svg/>', reprintRecommended: false }] });
    await settle(h);
    const tile = el.querySelector('[data-testid="label-preview"] .ww-label-tile')!;
    expect(tile.textContent).toContain('M3R8T1');
    expect(tile.textContent).toContain('AST-000150 - Coolant pump A');
    expect(tile.textContent).toContain('Northgate / Line 2');
    expect(tile.textContent).toContain('Acme Manufacturing');
    expect(tile.querySelector('img')?.getAttribute('alt')).toBe('QR code for M3R8T1');

    [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === lbl.print.printBtn)!.click();
    const pr = await request(http, '/api/v1/labels/print', 'POST');
    const body = pr.request.body as Record<string, unknown>;
    expect(body['selection']).toEqual({ assetIds: ['a2'] });
    expect(body['reprintReason']).toBeNull();
    pr.flush({ recordIds: ['r1'], output: 'html', contentType: 'text/html', fileName: 'labels.html', content: '<html></html>' });
    await settle(h);
  });

  it('a role without labels.create sees the denied banner and Print is unavailable with the reason', async () => {
    const { el } = await open(['labels.view', 'assets.view']);
    expect(el.querySelector('[role="alert"] h2')?.textContent).toBe(lbl.print.deniedTitle);
    expect(el.querySelector('#print-why')?.textContent).toBe(lbl.print.printDenied);
  });
});

describe('asset detail Labels section (AST-24)', () => {
  it('lists print records and recommends a reprint when the tag changed', async () => {
    const http = bed();
    signInAs(['labels.view', 'labels.create']);
    const f = TestBed.createComponent(AssetLabelsSection);
    f.componentRef.setInput('assetId', 'a1');
    f.detectChanges();
    (await request(http, '/api/v1/labels/assets/a1')).flush([
      { id: 'r1', assetId: 'a1', printedAt: '2026-05-03T14:20:00Z', printedBy: 'Pat Planner', formatName: 'Sheet 2x5', codePrinted: 'K7Q2M9', tagPrinted: 'P-2', copies: 1, reprintReason: null, reprintRecommended: true },
    ]);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('h2')?.textContent).toBe(lbl.section.title);
    expect(el.textContent).toContain('K7Q2M9');
    expect(el.textContent).toContain(lbl.section.reprintNote);
    expect(el.querySelector('a.ww-btn')?.textContent?.trim()).toBe(lbl.section.reprintLabel);
  });
});

describe('scr-idn-badge-signin (PLT-53)', () => {
  // PLT-53 AC9: no secure camera context, so the typed badge code is offered with the reason
  it('typed badge code, then PIN: a wrong PIN shows the attempts; the right PIN signs in with inspect and report only', async () => {
    const http = bed();
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/badge?org=acme');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain(lbl.badge.noCameraTitle); // jsdom is not a secure context: the typed code is offered with the reason (AC9)
    type(el, '#bc', 'WWB:ABCDE-FGHJK-MNPQR-STVWX');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const check = await request(http, '/api/v1/auth/badge/check', 'POST');
    expect((check.request.body as Record<string, unknown>)['code']).toBe('ABCDE-FGHJK-MNPQR-STVWX');
    check.flush({ status: 'pin_required' });
    await settle(h);
    type(el, '#pn', '9753');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/auth/badge/sign-in', 'POST')).flush({ status: 'failed', attemptsUsed: 2, attemptsAllowed: 5, detail: 'x' }, { status: 401, statusText: 'Unauthorized' });
    await settle(h);
    expect(el.querySelector('#pn-e')?.textContent).toBe('PIN not accepted. 2 of 5 attempts used.');

    type(el, '#pn', '2580');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/auth/badge/sign-in', 'POST')).flush({ status: 'signed_in', userName: 'Dana Driver', siteNames: ['Riverside Depot'] });
    (await request(http, '/api/v1/auth/me')).flush({ user: { id: 'u9', name: 'Dana Driver', email: 'd@x.test' }, organization: ORG, permissions: ['assets.view'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 300_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 3600_000).toISOString(), warningSeconds: 60 } });
    await settle(h);
    expect(el.textContent).toContain('Signed in as Dana Driver');
    expect(el.textContent).toContain('Riverside Depot: inspect and report only.');
    expect(TestBed.inject(Session).signInRoute).toBe('/badge');
    expect(TestBed.inject(BadgeMemory).code).toBe('ABCDE-FGHJK-MNPQR-STVWX');
    TestBed.inject(Session).clear();
  });

  it('an unknown, revoked or other-organization badge gets the one generic refusal', async () => {
    const http = bed();
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/badge');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#bc', 'ZZZZZ-ZZZZZ-ZZZZZ-ZZZZZ');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/auth/badge/check', 'POST')).flush({ status: 'failed', detail: 'x' }, { status: 401, statusText: 'Unauthorized' });
    await settle(h);
    expect(el.querySelector('[role="alert"] h2')?.textContent).toBe(lbl.badge.errorTitle);
    expect(el.querySelector('#pn')).toBeNull();
  });

  it('after the idle timeout the remembered badge needs only the PIN', async () => {
    bed();
    TestBed.inject(BadgeMemory).code = 'ABCDE-FGHJK-MNPQR-STVWX';
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/badge?reason=timeout');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain(lbl.badge.idleTitle);
    expect(el.querySelector('#pn')).not.toBeNull();
    TestBed.inject(BadgeMemory).code = null;
  });
});

describe('user detail Badge and PIN (PLT-53)', () => {
  it('shows the badge status without the code or PIN and offers revoke and reset to an administrator', async () => {
    const http = bed();
    signInAs(['users.view', 'users.administer']);
    const f = TestBed.createComponent(BadgeAdminSection);
    f.componentRef.setInput('userId', 'u9');
    f.componentRef.setInput('userName', 'Dana Driver');
    f.detectChanges();
    (await request(http, '/api/v1/users/u9/badge')).flush({ id: 'b1', status: 'issued', issuedAt: '2026-03-02T10:00:00Z', revokedAt: null, revokeReason: null,
      lockedUntil: null, failedPinAttempts: 0, pinSet: true, eligible: true, ineligibleReason: null });
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.textContent).toContain(lbl.badgeAdmin.issuedChip);
    expect(el.textContent).toContain(lbl.badgeAdmin.neverShown);
    const buttons = [...el.querySelectorAll('button')].map((b) => b.textContent?.trim());
    expect(buttons).toEqual([lbl.badgeAdmin.reissue, lbl.badgeAdmin.revoke, lbl.badgeAdmin.resetPin]);
  });
});
