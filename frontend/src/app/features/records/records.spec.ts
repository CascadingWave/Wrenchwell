import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { en } from '../../core/i18n';
import { AuditEventDetailPage } from '../audit/audit';
import { periodText } from './common';
import { HoldFormPage, validateHold } from './holds';
import { PolicyDetailPage, PolicyListPage, policyRows } from './retention';
import { validateExport } from './exports';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

/** Waits for the screen to issue a request (navigation and loading are asynchronous), then returns it. */
async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
  h.detectChanges();
}

const RECORD_TYPES = [
  { id: 'rt-users', code: 'user', name: 'Users and roles', owningModule: 'idn', tableName: 'app.app_user', triggerEvent: 'deactivated', purgeSupported: false, description: 'People' },
  { id: 'rt-holds', code: 'legal_hold', name: 'Holds', owningModule: 'aud', tableName: 'rules.legal_hold', triggerEvent: 'created', purgeSupported: false, description: 'Holds' },
];

const POLICY = {
  id: 'p1', recordTypeId: 'rt-users', recordTypeCode: 'user', recordTypeName: 'Users and roles', periodValue: 7, periodUnit: 'year', triggerEvent: 'deactivated',
  basis: 'company_policy', sourceCitation: null, version: 1, effectiveFrom: '2026-01-01', effectiveTo: null, scope: 'org_override', approvedBy: 'u2', approvedByName: 'Sam Supervisor', current: true,
};

describe('Decision D32: no retention period is invented', () => {
  it('periodText reads the no-policy wording without a policy, never blank or a number', () => {
    expect(periodText(null)).toBe('No policy set: records are kept and not stamped');
    expect(periodText(null)).not.toMatch(/\d/);
    expect(periodText({ periodValue: 7, periodUnit: 'year' })).toBe('7 years');
    expect(periodText({ periodValue: 1, periodUnit: 'month' })).toBe('1 month');
  });

  it('policyRows lists a record type with no policy as its own row', () => {
    const rows = policyRows(RECORD_TYPES, [POLICY], '');
    expect(rows.map((r) => [r.recordTypeName, r.policy?.id ?? null])).toEqual([['Users and roles', 'p1'], ['Holds', null]]);
  });

  describe('screens', () => {
    let http: HttpTestingController;
    beforeEach(() => {
      TestBed.configureTestingModule({
        providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
          { path: 'records/retention', component: PolicyListPage },
          { path: 'records/retention/:id', component: PolicyDetailPage },
        ])],
      });
      http = TestBed.inject(HttpTestingController);
      signInAs(['records.view']);
    });

    it('the policy list shows the no-policy wording in the Period column of a type without a policy', async () => {
      const h = await RouterTestingHarness.create();
      const nav = h.navigateByUrl('/records/retention');
      (await request(http, '/api/v1/records/record-types')).flush(RECORD_TYPES);
      (await request(http, '/api/v1/records/policies')).flush([POLICY]);
      await nav;
      await settle(h);
      const rows = [...(h.routeNativeElement as HTMLElement).querySelectorAll('tbody tr')];
      expect(rows.length).toBe(2);
      const holdsRow = rows.find((r) => r.textContent?.includes('Holds'))!;
      const periodCell = holdsRow.querySelectorAll('td')[1];
      expect(periodCell.textContent?.trim()).toBe(en.rec.noPolicy);
      expect(periodCell.textContent).not.toMatch(/\d/);
      const usersRow = rows.find((r) => r.textContent?.includes('Users and roles'))!;
      expect(usersRow.querySelectorAll('td')[1].textContent?.trim()).toBe('7 years');
      // an auditor (view only) cannot create a new version: UX1 rule 9.4 shows the main action disabled with the reason
      const main = [...(h.routeNativeElement as HTMLElement).querySelectorAll('.ww-pagehead button')].find((b) => b.textContent?.trim() === 'New override version');
      expect(main?.hasAttribute('disabled')).toBe(true);
      expect(document.getElementById(main!.getAttribute('aria-describedby')!)?.textContent).toContain('Ask an administrator to create an override version.');
      expect((h.routeNativeElement as HTMLElement).querySelector('a[href^="/records/retention/"].ww-btn--primary')).toBeNull();
      expect(h.routeNativeElement?.textContent).toContain('Read only for this role');
    });

    it('the policy detail of a type with no approved policy reads the no-policy wording as its current period', async () => {
      const h = await RouterTestingHarness.create();
      const nav = h.navigateByUrl('/records/retention/rt-holds');
      (await request(http, '/api/v1/records/record-types')).flush(RECORD_TYPES);
      (await request(http, '/api/v1/records/policies')).flush([]);
      (await request(http, '/api/v1/records/proposals')).flush([]);
      await nav;
      await settle(h);
      const el = h.routeNativeElement as HTMLElement;
      expect(el.querySelector('[data-testid="current-period"]')?.textContent?.trim()).toBe(en.rec.noPolicy);
      expect(el.querySelector('form')).toBeNull();
    });
  });
});

describe('scr-aud-event-detail is read only (PLT-22 AC7)', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'audit/events/:id', component: AuditEventDetailPage }])],
    });
    http = TestBed.inject(HttpTestingController);
    signInAs(['audit.view', 'audit.export', 'records.export', 'records.administer', 'roles.edit']);
  });

  it('offers no control that edits, corrects or deletes the event', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/audit/events/e2');
    (await request(http, '/api/v1/audit/events/e2')).flush({
      id: 'e2', seq: 42, occurredAt: '2026-10-30T13:14:07Z', actorId: 'u-me', actorKind: 'user', actorName: 'Avery Admin', actorRoleSnapshot: 'Administrator',
      clientTime: null, deviceId: null, clientClockOffsetMs: null, syncedAt: null, action: 'role.created', entityType: 'role', entityId: 'r1',
      fieldName: null, oldValue: null, newValue: '{"name":"Auditors"}', reason: null, requestId: 'q1', clientOperationKey: null, sessionId: 's1', sourceAddress: '127.0.0.1',
      source: 'ui', siteId: null, prevHash: 'a'.repeat(64), rowHash: 'b'.repeat(64), previousId: 'e1', nextId: null,
    });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('h1')?.textContent).toContain('Audit event 42');
    expect(el.querySelector('.ww-banner--locked')?.textContent).toContain('Read only');
    // no field is editable
    expect(el.querySelectorAll('input, textarea, select, form').length).toBe(0);
    // no action edits or removes the event, even for a user holding every edit permission
    const controls = [...el.querySelectorAll('button, a')].map((c) => c.textContent?.trim() ?? '');
    for (const c of controls) expect(c).not.toMatch(/edit|delete|remove|correct|save|update/i);
    expect(controls).toContain('Previous event');
    expect(controls).toContain('Export this record with audit trail');
    // the latest event cannot move forward, and says why
    expect(el.textContent).toContain('This is the latest event.');
  });
});

describe('scr-aud-hold-form validation', () => {
  it('validateHold requires a target and a reason, checks identifiers and the date order', () => {
    const base = { scopeKind: 'record' as const, target: '', recordTypeId: '', dateFrom: '', dateTo: '', reason: '' };
    expect(validateHold(base)).toEqual({ scopeRecordId: 'Scope target is required.', reason: 'Reason is required.' });
    expect(validateHold({ ...base, target: 'AST-000099', reason: 'Dispute' })).toEqual({ scopeRecordId: en.rec.uuidInvalid });
    expect(validateHold({ ...base, target: '3f2a9c1e-1111-4222-8333-444455556666', reason: 'Dispute' })).toEqual({});
    expect(validateHold({ ...base, scopeKind: 'record_type_range', reason: 'x' })).toEqual({ scopeRecordTypeId: 'Scope target is required.' });
    expect(validateHold({ ...base, scopeKind: 'record_type_range', recordTypeId: 't', dateFrom: '2026-10-30', dateTo: '2026-10-01', reason: 'x' }))
      .toEqual({ dateTo: 'The end date is before the start date.' });
  });

  it('shows the errors at the fields and a summary, and sends nothing', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'records/holds/new', component: HoldFormPage }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['records.view', 'records.administer']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/records/holds/new');
    (await request(http, '/api/v1/records/record-types')).flush(RECORD_TYPES);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    // every input has a visible label; required is marked in text
    expect(el.querySelector('label[for="tg"]')?.textContent).toContain('(required)');
    expect(el.querySelector('label[for="rs"]')?.textContent).toContain('(required)');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('2 field(s) need attention');
    expect(el.querySelector('#tg-e')?.textContent).toBe('Scope target is required.');
    expect(el.querySelector('#rs-e')?.textContent).toBe('Reason is required.');
    expect(el.querySelector('#tg')?.getAttribute('aria-describedby')).toContain('tg-e');
    http.expectNone('/api/v1/records/holds');
  });
});

describe('scr-aud-export-add validation', () => {
  it('needs a scope for the chosen kind and at least one format', () => {
    const base = { kind: 'single_record' as const, entityType: '', entityId: '', from: '', to: '', readable: false, electronic: false, deliveredTo: '' };
    expect(Object.keys(validateExport(base)).sort()).toEqual(['entityId', 'formats']);
    expect(validateExport({ ...base, kind: 'tenant_full', readable: true })).toEqual({});
    expect(validateExport({ ...base, kind: 'audit_packet', from: '2026-10-30', to: '2026-10-01', electronic: true })).toEqual({ from: 'The end date is before the start date.' });
  });
});
