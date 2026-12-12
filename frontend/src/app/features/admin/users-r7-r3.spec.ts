import { Routes } from '@angular/router';
import { routes } from '../../app.routes';
import { links, seen, text } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';

/**
 * Run 7 R3 (QA qa12, red first), ONB-R7-1 on scr-idn-user-list (/admin/users). Contract frontend/e2e/run7-r3-contract.md section 1:
 * a secondary link "Import people" to /imports/new?kind=users in the page head, shown only with users.create AND imports.create; the main
 * action "Invite user" is unchanged.
 */

afterEach(() => { seen.length = 0; });

function usersRoutes(): Routes {
  const shell = routes.find((r) => r.path === '' && !!r.children)!.children!;
  return shell.filter((r) => r.path === 'admin/users');
}

const PAGE = { items: [{ id: 'u1', fullName: 'Theo Tech', email: 'theo@acme.test', status: 'active', roles: [], lastSignInAt: null }], total: 1, pageNumber: 1, pageSize: 25 };
const table = { '/api/v1/users': PAGE, '/api/v1/roles': [] };
const importLink = (el: HTMLElement) => links(el, /^\/imports\/new\?kind=users$/);

describe('scr-idn-user-list Import people (ONB-R7-1, Run 7 R3)', () => {
  it('ONB_R7_1_GivenUsersCreateAndImportsCreate_WhenTheListOpens_ThenImportPeopleLinksTheUsersImportBesideInviteUser', async () => {
    const o = await openRoutes(usersRoutes(), '/admin/users', table, ['users.view', 'users.create', 'imports.view', 'imports.create'], null);
    const a = importLink(o.el);
    expect(a.length, 'one Import people link').toBe(1);
    expect(text(a[0])).toBe('Import people');
    const head = o.el.querySelector('.ww-pagehead')!;
    expect(head.contains(a[0]), 'in the page head').toBe(true);
    expect(text(head)).toContain('Invite user');
  });

  it('ONB_R7_1_GivenNoImportsCreate_WhenTheListOpens_ThenNoImportPeopleLink', async () => {
    const o = await openRoutes(usersRoutes(), '/admin/users', table, ['users.view', 'users.create', 'imports.view'], null);
    expect(importLink(o.el).length).toBe(0);
    expect(text(o.el)).not.toContain('Import people');
  });

  it('ONB_R7_1_GivenNoUsersCreate_WhenTheListOpens_ThenNoImportPeopleLink', async () => {
    const o = await openRoutes(usersRoutes(), '/admin/users', table, ['users.view', 'imports.view', 'imports.create'], null);
    expect(importLink(o.el).length).toBe(0);
  });
});
