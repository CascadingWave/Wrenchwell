import { takeLinkToken } from './link-token';

/**
 * Run 7 R2b, CO-R7-18 rows 5 and 6 (leads (f)(g) and (h)). Contract:
 * - a malformed fragment is no token, but it no longer hides a valid path or query token: fall through to the path token,
 *   then the query token (RED before the fix: the helper returns null before the fallbacks);
 * - a decoded fragment is trimmed and a blank value is no token (falls through; null when nothing else is there), so a
 *   whitespace-only setup token never reaches the setup step (RED before the fix: ' ' is returned);
 * - unchanged: a valid fragment still wins over the path token, and a prefix mismatch still yields no fragment token.
 */
describe('CO-R7-18 AC2 takeLinkToken fall-through and blank fragment', () => {
  it('CO_R7_18_AC2_GivenMalformedFragmentAndPathToken_WhenTaken_ThenPathToken', () => {
    expect(takeLinkToken({ hash: '#%', pathToken: 'abc' })).toBe('abc');
    expect(takeLinkToken({ hash: '#abc%', pathToken: 'p.token' })).toBe('p.token');
  });

  it('CO_R7_18_AC2_GivenMalformedFragmentAndQueryToken_WhenTaken_ThenQueryToken', () => {
    expect(takeLinkToken({ hash: '#setup=%', pathToken: null, queryToken: 'q-token', prefix: 'setup=' })).toBe('q-token');
    expect(takeLinkToken({ hash: '#%E0%A4%A', pathToken: null, queryToken: 'q2' })).toBe('q2');
  });

  it('CO_R7_18_AC2_GivenWhitespaceOnlyFragment_WhenTaken_ThenNull', () => {
    expect(takeLinkToken({ hash: '#setup=%20', pathToken: null, prefix: 'setup=' })).toBeNull();
    expect(takeLinkToken({ hash: '#%20%20', pathToken: null })).toBeNull();
    // a blank fragment falls through like a missing one
    expect(takeLinkToken({ hash: '#setup=%20', pathToken: null, queryToken: 'q3', prefix: 'setup=' })).toBe('q3');
  });

  it('CO_R7_18_AC2_GivenValidFragmentAndPathToken_WhenTaken_ThenFragmentWinsAndIsTrimmed', () => {
    expect(takeLinkToken({ hash: '#org.tok', pathToken: 'path' })).toBe('org.tok');
    expect(takeLinkToken({ hash: '#setup=tok%20', pathToken: null, prefix: 'setup=' })).toBe('tok');
  });

  it('CO_R7_18_AC2_GivenPrefixMismatch_WhenTaken_ThenNoFragmentToken', () => {
    expect(takeLinkToken({ hash: '#other=tok', pathToken: null, prefix: 'setup=' })).toBeNull();
    expect(takeLinkToken({ hash: '#other=tok', pathToken: null, queryToken: 'q4', prefix: 'setup=' })).toBe('q4');
  });
});
