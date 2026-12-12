import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { CalAsset } from '../parts/cal-asset';
import { Session } from '../../core/session';
import { editDraft, updateBody, withServerVersion } from './asset-detail';
import { AssetDetail } from './models';

/**
 * Run 5 R4b (INV-30, R4 E2E finding): ticking "Measuring instrument" saves at once (PUT /assets/{id}/measuring-instrument) and the server bumps the
 * asset's row version. The page then takes the server's row version (withServerVersion) while keeping what the person typed, so the page's own
 * Save sends the current version (no 412). Pure logic; the asset is synthetic.
 */
describe('Run 5 R4b asset detail after the instrument flag', () => {
  const asset = { id: 'a1', tag: 'PG-021', name: 'Pressure gauge', rowVersion: 4, measuringInstrument: false, calibrationStatus: null } as unknown as AssetDetail;

  it('R5R4_AST_GivenTheFlagSaved_WhenTheServerVersionIsTaken_ThenOnlyTheVersionAndInstrumentFieldsChange', () => {
    const next = withServerVersion(asset, { rowVersion: 5, measuringInstrument: true, calibrationStatus: 'never' });
    expect([next.rowVersion, next.measuringInstrument, next.calibrationStatus]).toEqual([5, true, 'never']);
    expect([next.id, next.tag, next.name]).toEqual(['a1', 'PG-021', 'Pressure gauge']);
    expect(asset.rowVersion, 'the page value is not mutated').toBe(4);
  });

  it('R5R4_AST_GivenAnEditMadeBeforeTheFlag_WhenSaved_ThenTheBodyCarriesTheFreshVersionAndTheEdit', () => {
    const draft = { ...editDraft(asset), name: 'Pressure gauge 0-300 psi' };
    const next = withServerVersion(asset, { rowVersion: 5, measuringInstrument: true, calibrationStatus: 'never' });
    const body = updateBody(draft, null, false, [], next.rowVersion);
    expect(body['rowVersion']).toBe(5);
    expect(body['name']).toBe('Pressure gauge 0-300 psi');
  });

  it('R5R4_AST_GivenTheFlagTicked_WhenThePutIsInFlight_ThenTheSectionReportsPendingUntilTheAnswerAndChangedAfter', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    TestBed.inject(Session).me.set({
      user: { id: 'u1', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
      permissions: ['assets.edit', 'inventory.view', 'inventory.create'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    } as never);
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(CalAsset);
    f.componentRef.setInput('assetId', 'a1');
    f.componentRef.setInput('instrument', false);
    const events: string[] = [];
    f.componentInstance.pending.subscribe((v) => events.push(`pending:${v}`));
    f.componentInstance.changed.subscribe(() => events.push('changed'));
    f.detectChanges();
    const done = f.componentInstance.toggle(true);
    expect(events).toEqual(['pending:true']);
    const put = http.expectOne((r) => r.method === 'PUT' && r.url.endsWith('/assets/a1/measuring-instrument'));
    expect(put.request.headers.has('X-Client-Operation-Id')).toBe(true);
    put.flush({ id: 'a1', measuringInstrument: true, calibrationStatus: 'never' });
    await done;
    expect(events, 'the page refreshes the version after "changed" and then ends the lock').toEqual(['pending:true', 'changed']);
  });

  it('R5R4_AST_GivenTheFlagPutFails_WhenAnswered_ThenPendingEndsAtOnce', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    TestBed.inject(Session).me.set({
      user: { id: 'u1', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
      permissions: ['assets.edit'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    } as never);
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(CalAsset);
    f.componentRef.setInput('assetId', 'a1');
    const events: string[] = [];
    f.componentInstance.pending.subscribe((v) => events.push(`pending:${v}`));
    f.componentInstance.changed.subscribe(() => events.push('changed'));
    f.detectChanges();
    const done = f.componentInstance.toggle(true);
    http.expectOne((r) => r.method === 'PUT').flush({ status: 403, title: 'Forbidden', detail: 'Needs assets.edit at the site.' }, { status: 403, statusText: 'Forbidden' });
    await done;
    expect(events).toEqual(['pending:true', 'pending:false']);
    expect(f.componentInstance.flag()).toBe(false);
  });
});
