import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Me, Session } from '../../core/session';
import { pur } from '../purchasing/pur-strings';
import { prt } from './parts-strings';

/**
 * Run 5 R4b demo defect: the part catalogue, vendors and the inventory settings are organization-wide writes (the server's OnAllSites), so the
 * screens enable them only for a permission held on ALL sites: GET /auth/me allSitesPermissions, read by Session.canOnAllSites. A grant limited to
 * named sites (Storeroom user, North Plant only) shows the control disabled with the reason; an older answer without the field means none.
 */
function me(permissions: string[], allSitesPermissions?: string[]): Me {
  return {
    user: { id: 'u1', name: 'Robin Storeroom', email: 'robin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
    permissions, ...(allSitesPermissions ? { allSitesPermissions } : {}), sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  };
}

describe('Run 5 R4b permissions held on all sites', () => {
  let session: Session;
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    session = TestBed.inject(Session);
  });

  it('R5R4_ALLSITES_GivenAnAllSitesGrant_WhenAsked_ThenCanOnAllSites', () => {
    session.me.set(me(['inventory.create', 'inventory.edit'], ['inventory.create', 'inventory.edit']));
    expect([session.canOnAllSites('inventory.create'), session.canOnAllSites('inventory.edit')]).toEqual([true, true]);
  });

  it('R5R4_ALLSITES_GivenANamedSiteGrant_WhenAsked_ThenCanButNotOnAllSites', () => {
    session.me.set(me(['inventory.view', 'inventory.create'], ['inventory.view']));
    expect(session.can('inventory.create')).toBe(true);
    expect(session.canOnAllSites('inventory.create')).toBe(false);
    expect(session.canOnAllSites('inventory.view')).toBe(true);
  });

  it('R5R4_ALLSITES_GivenAnAllSitesKeyWithoutThePermission_WhenAsked_ThenNo', () => {
    session.me.set(me([], ['inventory.create']));
    expect(session.canOnAllSites('inventory.create')).toBe(false);
  });

  it('R5R4_ALLSITES_GivenAnAnswerWithoutTheField_WhenAsked_ThenNoneAreAllSites', () => {
    session.me.set(me(['inventory.create']));
    expect(session.canOnAllSites('inventory.create')).toBe(false);
    session.me.set(null);
    expect(session.canOnAllSites('inventory.create')).toBe(false);
  });

  it('R5R4_ALLSITES_GivenTheReasons_WhenRead_ThenTheExactCopy', () => {
    expect(prt.list.createAllSitesWhy).toBe('Adding a part needs the create permission at every site.');
    expect(prt.detail.editAllSitesWhy).toBe('Changing a part needs the edit permission at every site.');
    expect(pur.vendors.createAllSitesWhy).toBe('Adding a vendor needs the create permission at every site.');
  });
});
