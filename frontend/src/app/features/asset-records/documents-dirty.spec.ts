import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { AssetDocuments } from './documents';
import { AssetDocumentsView, DocumentRow } from './models';

/**
 * Review M4, kept by the OF1 mechanism (Orchestrator 2026-11-01): the asset documents Add and Revise forms carry stable
 * keys (document-add, document-revise), and start() forgets the form being left. Typing in Add and then opening Revise
 * leaves no stale Add key, so no false "Leave this page?"; the Revise form is tracked on its own key.
 */
const MANUAL: DocumentRow = {
  id: 'd1', title: 'Pump manual', categoryValueId: 'cat-m', categoryLabel: 'Manual', description: null, status: 'current', currentRevisionNo: 1, offlineWanted: false,
  archivedAt: null, rowVersion: 1,
  revisions: [{ id: 'r1', revisionNo: 1, fileName: 'manual.pdf', contentType: 'application/pdf', sizeBytes: 2048, sha256: '1'.repeat(64), revisionNote: null,
    effectiveDate: null, uploadedAt: '2026-10-30T14:00:00Z', uploadedByName: 'Pat Planner', supersededAt: null, current: true }],
};
const DOCS: AssetDocumentsView = {
  assetId: 'a1', items: [MANUAL], categories: [{ id: 'cat-m', label: 'Manual', active: true, detail: 'manual' }],
  rules: { extensions: ['.pdf'], contentTypes: ['application/pdf'], maxBytes: 26214400, citation: 'Wrenchwell platform default' },
  permissions: { canAdd: true, canRevise: true, canArchive: true, readOnlyReason: null },
};

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(f: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r, 0));
    f.detectChanges();
  }
}

function typeIn(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

describe('asset documents Add and Revise keep the unsaved state honest (M4 with OF1)', () => {
  let app: HTMLElement;

  afterEach(() => app?.remove());

  it('typing in Add, then opening Revise forgets the Add form; typing in Revise marks the page dirty again', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
        { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }],
    });
    const http = TestBed.inject(HttpTestingController);
    const tracker = TestBed.inject(DirtyTracker);
    app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);

    const f = TestBed.createComponent(AssetDocuments);
    main.appendChild(f.nativeElement);
    f.componentRef.setInput('assetId', 'a1');
    f.detectChanges();
    (await request(http, '/api/v1/assets/a1/documents')).flush(DOCS);
    await settle(f);
    const el = f.nativeElement as HTMLElement;

    f.componentInstance.start({ kind: 'add' });
    await settle(f);
    expect(el.querySelector('form[data-ww-form="document-add"]')).not.toBeNull();
    typeIn(el, '#doc-title', 'Wiring diagram');
    expect(tracker.dirty()).toBe(true);

    f.componentInstance.start({ kind: 'revise', doc: MANUAL });
    await settle(f);
    expect(el.querySelector('form[data-ww-form="document-revise"]')).not.toBeNull();
    expect(tracker.dirty()).toBe(false); // the Add draft was dropped by start(); no false "Leave this page?"

    typeIn(el, '#rev-note', 'Rev 2 from the vendor');
    expect(tracker.dirty()).toBe(true);
  });
});
