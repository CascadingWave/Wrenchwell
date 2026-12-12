import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { downloadCsv } from './reports-r3';

/**
 * Run 7 Gate 4 self-close code review round 2, finding 1 (QA qa22, red first). The GET catalog and saved export routes queue a file above
 * queue_rows; the Developer's chosen fix lets them queue only when the request carries X-Requested-With: XMLHttpRequest (a header a
 * cross-site navigation cannot send). The app's own download helper (reports-r3.ts downloadCsv) therefore sends that header on its GET.
 * Plain HttpClient with the testing backend (no app interceptors): the header must come from the helper itself.
 */

function setup(): { http: HttpClient; ctl: HttpTestingController } {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { http: TestBed.inject(HttpClient), ctl: TestBed.inject(HttpTestingController) };
}

const queued = { id: 'r-cr2', state: 'queued', reportKind: 'catalog', reportCode: 'RW-PT-01', rowCount: 3 };

describe('CR2_1 downloadCsv sends X-Requested-With', () => {
  it('CR2_1 GivenCatalogExport_WhenDownloaded_ThenGetCarriesXRequestedWithXmlHttpRequest', async () => {
    const { http, ctl } = setup();
    const p = downloadCsv<typeof queued>(http, '/reports/catalog/RW-PT-01/export', { siteId: 's1' });
    const req = ctl.expectOne((r) => r.url === '/api/v1/reports/catalog/RW-PT-01/export');
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.get('X-Requested-With'), 'the app download names itself (X-Requested-With)').toBe('XMLHttpRequest');
    req.flush(new Blob([JSON.stringify(queued)], { type: 'application/json' }), { status: 202, statusText: 'Accepted' });
    expect((await p)?.id).toBe('r-cr2');
  });

  it('CR2_1 GivenSavedExport_WhenDownloaded_ThenGetCarriesXRequestedWithXmlHttpRequest', async () => {
    const { http, ctl } = setup();
    const p = downloadCsv<typeof queued>(http, '/reports/saved/sr1/export', {});
    const req = ctl.expectOne((r) => r.url === '/api/v1/reports/saved/sr1/export');
    expect(req.request.headers.get('X-Requested-With'), 'the app download names itself (X-Requested-With)').toBe('XMLHttpRequest');
    req.flush(new Blob([JSON.stringify({ ...queued, reportKind: 'saved' })], { type: 'application/json' }), { status: 202, statusText: 'Accepted' });
    expect((await p)?.state).toBe('queued');
  });

  it('CR2_1 sibling GivenCatalogExport_WhenDownloaded_ThenTheQueryIsKeptAndEmptyValuesDropped', async () => {
    const { http, ctl } = setup();
    const p = downloadCsv(http, '/reports/catalog/RW-PT-01/export', { siteId: 's1', from: '', to: null });
    const req = ctl.expectOne((r) => r.url === '/api/v1/reports/catalog/RW-PT-01/export');
    expect(req.request.params.get('siteId')).toBe('s1');
    expect(req.request.params.has('from')).toBe(false);
    expect(req.request.params.has('to')).toBe(false);
    req.flush(new Blob([JSON.stringify(queued)], { type: 'application/json' }), { status: 202, statusText: 'Accepted' });
    await p;
  });
});
