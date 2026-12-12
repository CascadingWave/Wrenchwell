import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { AppDialog, LeaveChoice } from '../shell/app-dialog';
import { DirtyTracker } from '../shell/dirty';
import { Me, Session } from './session';

/**
 * Run 2 Round B, C-04: the Session drives the drafts. timedOut() captures the dirty opted-in forms of the signed-in person
 * BEFORE the existing dirty.clear(); signOut() purges every ww.draft. key (and keeps ww.setup.codesShown); a successful load
 * of the principal purges drafts of any other organization or user. Reached through sessionStorage only (no import of the
 * new module), so this file compiles today and fails at run time.
 */
@Component({ template: '' })
class Blank {}

const me = (user = 'u1', org = 'o1'): Me => ({
  user: { id: user, name: 'Ada Admin', email: 'admin@acme.test' },
  organization: { id: org, code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: ['users.view'], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

function draftKeys(): string[] {
  const out: string[] = [];
  for (let i = 0; i < sessionStorage.length; i++) {
    const k = sessionStorage.key(i)!;
    if (k.startsWith('ww.draft.')) out.push(k);
  }
  return out.sort();
}

async function request(http: HttpTestingController, url: string, method: string): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

describe('Session and drafts (C-04)', () => {
  let root: HTMLElement;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(),
        provideRouter([{ path: 'sign-in', component: Blank }, { path: 'badge', component: Blank }, { path: '**', component: Blank }]),
        { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'discard') } },
      ],
    });
    root = document.createElement('div');
    root.className = 'ww-app';
    root.innerHTML = `<main>
      <form data-ww-form="qualification-form" data-ww-restore data-ww-restore-context="new"><input name="cert" value=""><input type="password" name="pw" value=""></form>
    </main>`;
    document.body.appendChild(root);
  });

  afterEach(() => {
    root.remove();
    sessionStorage.clear();
  });

  it('C04_AC1_GivenDirtyOptedInForm_WhenSessionTimesOut_ThenDraftWrittenBeforeDirtyCleared', async () => {
    const session = TestBed.inject(Session);
    const tracker = TestBed.inject(DirtyTracker);
    session.me.set(me());
    const cert = root.querySelector('[name="cert"]') as HTMLInputElement;
    cert.value = 'C-TIMEOUT-1';
    cert.dispatchEvent(new Event('input', { bubbles: true }));
    const pw = root.querySelector('[name="pw"]') as HTMLInputElement;
    pw.value = 'PW-NEVER-STORED';
    pw.dispatchEvent(new Event('input', { bubbles: true }));
    expect(tracker.dirty()).toBe(true);

    session.timedOut();
    await new Promise((r) => setTimeout(r, 0));

    const keys = draftKeys().filter((k) => k.startsWith('ww.draft.v1.o1.u1.'));
    expect(keys.length).toBe(1);
    const raw = sessionStorage.getItem(keys[0])!;
    expect(JSON.parse(raw).forms['qualification-form'].fields['cert']).toBe('C-TIMEOUT-1');
    expect(raw).not.toContain('PW-NEVER-STORED');
    expect(tracker.dirty()).toBe(false); // the existing clear still happens, after the capture
  });

  it('C04_AC5_GivenNoDirtyOptedInForm_WhenSessionTimesOut_ThenNothingWritten', async () => {
    const session = TestBed.inject(Session);
    session.me.set(me());
    session.timedOut();
    await new Promise((r) => setTimeout(r, 0));
    const keys = draftKeys();
    for (const k of keys) expect(Object.keys(JSON.parse(sessionStorage.getItem(k)!).forms ?? {})).toEqual([]);
  });

  it('C04_AC4_GivenDrafts_WhenSignedOutExplicitly_ThenEveryDraftKeyPurgedAndCodesShownKept', async () => {
    const session = TestBed.inject(Session);
    const http = TestBed.inject(HttpTestingController);
    session.me.set(me());
    sessionStorage.setItem('ww.draft.v1.o1.u1./admin/users/u2', JSON.stringify({ savedAt: new Date().toISOString(), url: '/admin/users/u2', forms: {} }));
    sessionStorage.setItem('ww.draft.v1.o2.u7./x', '{}');
    sessionStorage.setItem('ww.setup.codesShown', '1');
    const done = session.signOut();
    (await request(http, '/api/v1/auth/sign-out', 'POST')).flush({});
    await done;
    expect(draftKeys()).toEqual([]);
    expect(sessionStorage.getItem('ww.setup.codesShown')).toBe('1');
  });

  it('C04_AC2_GivenDraftsOfAnotherUserOrOrg_WhenPrincipalLoads_ThenOnlyOwnDraftsRemain', async () => {
    const session = TestBed.inject(Session);
    const http = TestBed.inject(HttpTestingController);
    const now = new Date().toISOString();
    sessionStorage.setItem('ww.draft.v1.o1.u1./mine', JSON.stringify({ savedAt: now, url: '/mine', forms: { f: { context: null, fields: { a: 'mine' } } } }));
    sessionStorage.setItem('ww.draft.v1.o1.uOther./theirs', JSON.stringify({ savedAt: now, url: '/theirs', forms: { f: { context: null, fields: { a: 'theirs' } } } }));
    sessionStorage.setItem('ww.draft.v1.o2.u1./other-org', JSON.stringify({ savedAt: now, url: '/other-org', forms: { f: { context: null, fields: { a: 'org2' } } } }));
    sessionStorage.setItem('ww.setup.codesShown', '1');
    const loading = session.load();
    (await request(http, '/api/v1/auth/me', 'GET')).flush(me('u1', 'o1'));
    await loading;
    expect(draftKeys()).toEqual(['ww.draft.v1.o1.u1./mine']);
    expect(sessionStorage.getItem('ww.setup.codesShown')).toBe('1');
    session.clear();
  });
});
