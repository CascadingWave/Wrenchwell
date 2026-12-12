import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ReportsAccess } from './reports-access';
import { ACCESS_ADMIN, ACCESS_TECH, ACCESS_URL, Blank, TECH_PERMS, flushProblem, signInAs, tick } from './reports-spec-kit';

/**
 * Run 6 R1b (QA, red first), RPT-05 section 2 / A11: the reports access decision is the SERVER's (GET /api/v1/reports/access ->
 * ReportAccessView). The client never re-derives the catalog rule from permission keys: a person holding reports.view plus create/export keys
 * still gets catalog=false when the server says so. Contract assumed of ReportsAccess (QA proposal, named in the report):
 *   load(): Promise<ReportAccessView | null>  - asks the server once per sign-in; null when the person has no reports.view (no request) or the
 *                                              answer failed (the menu hides the group, nothing throws)
 *   view: Signal<ReportAccessView | null>     - the last answer
 */

function bed(): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }])] });
  return TestBed.inject(HttpTestingController);
}

async function answered<T>(http: HttpTestingController, p: Promise<T>, body: unknown, status = 200): Promise<T> {
  for (let i = 0; i < 20; i++) {
    const r = http.match((x) => x.url.split('?')[0] === ACCESS_URL && x.method === 'GET');
    if (r.length) {
      for (const q of r) status === 200 ? q.flush(body as object) : flushProblem(q, status, 'forbidden');
      break;
    }
    await tick();
  }
  return p;
}

describe('ReportsAccess (RPT-05, A11 server decision)', () => {
  it('R6R1_ACCESS_GivenTheServerSaysCatalog_WhenLoaded_ThenTheDecisionIsTheServerAnswer', async () => {
    const http = bed();
    signInAs(['reports.view', 'reports.administer']);
    const svc = TestBed.inject(ReportsAccess);
    const v = await answered(http, svc.load(), ACCESS_ADMIN);
    expect(v).toEqual(ACCESS_ADMIN);
    expect(svc.view()).toEqual(ACCESS_ADMIN);
  });

  it('R6R1_ACCESS_GivenCreateAndExportKeysButTheServerSaysNoCatalog_WhenLoaded_ThenNoCatalog', async () => {
    const http = bed();
    signInAs(['reports.view', 'reports.create', 'reports.export']); // keys that would satisfy A11 on the client: the server still decides
    const svc = TestBed.inject(ReportsAccess);
    const v = await answered(http, svc.load(), { ...ACCESS_TECH });
    expect(v?.catalog).toBe(false);
    expect(svc.view()?.catalog).toBe(false);
  });

  it('R6R1_ACCESS_GivenNoReportsView_WhenLoaded_ThenNoRequestAndNull', async () => {
    const http = bed();
    signInAs(['work_orders.view']);
    const svc = TestBed.inject(ReportsAccess);
    const v = await svc.load();
    await tick();
    expect(http.match((x) => x.url.split('?')[0] === ACCESS_URL).length, 'no request: no 403 in the failed-request counter').toBe(0);
    expect(v).toBeNull();
  });

  it('R6R1_ACCESS_GivenTheServerRefuses_WhenLoaded_ThenNullAndNothingThrows', async () => {
    const http = bed();
    signInAs(TECH_PERMS);
    const svc = TestBed.inject(ReportsAccess);
    const v = await answered(http, svc.load(), null, 403);
    expect(v).toBeNull();
    expect(svc.view()).toBeNull();
  });
});
