import { Location } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { op } from '../../core/strings/operator';
import { OperatorSignInPage } from './sign-in';

/**
 * Review fix round 2, RF2-04: an operator setup link whose token cannot be read (a malformed fragment "#setup=abc%", or
 * "?setup=" with an empty value) shows the existing invalid-link text (op.signIn.setupInvalid) instead of the plain sign-in
 * step, makes no setup request, and the address is cleaned.
 * The component is created directly (ActivatedRoute stubbed, the fragment written to the real address with history.replaceState,
 * which is where currentHash() reads it): Angular's router cannot open "#setup=abc%" at all (DefaultUrlSerializer throws on the
 * malformed fragment and navigates to '/'), so the page's own handling is tested here, as for the "?setup=" form.
 */
async function settle(f: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    f.detectChanges();
  }
}

describe('RF2-04 operator sign-in with an unreadable setup link', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    history.replaceState(null, '', '/');
  });

  async function openWith(url: string, query: Record<string, string>) {
    history.replaceState(null, '', url);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(query), paramMap: convertToParamMap({}) } } }],
    });
    const loc = TestBed.inject(Location);
    loc.replaceState(url.split('#')[0]); // the router's view of the address before the page runs
    const replaced: string[] = [];
    const real = loc.replaceState.bind(loc);
    vi.spyOn(loc, 'replaceState').mockImplementation((path: string, q?: string, state?: unknown) => {
      replaced.push(path + (q ? '?' + q : ''));
      real(path, q, state);
    });
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(OperatorSignInPage);
    f.detectChanges();
    await settle(f);
    return { el: f.nativeElement as HTMLElement, http, loc, replaced };
  }

  for (const [what, url, query] of [
    ['a malformed fragment #setup=abc%', '/operator/sign-in#setup=abc%', {}],
    ['an empty ?setup=', '/operator/sign-in?setup=', { setup: '' }],
  ] as const) {
    it(`RF2_04_GivenUnreadableSetupLink_WhenOpened_ThenAddressCleanedAndInvalidLinkTextShown (${what})`, async () => {
      const { el, http, loc, replaced } = await openWith(url, query);
      expect(el.textContent).toContain(op.signIn.setupInvalid);
      expect(http.match((r) => r.url.endsWith('/operator/auth/setup'))).toEqual([]); // no setup request
      expect(replaced.length).toBeGreaterThan(0); // the address was cleaned
      expect(loc.path(true)).not.toContain('#setup');
      expect(loc.path(true)).not.toContain('?setup');
      expect(window.location.href).not.toContain('setup=');
    });
  }
});
