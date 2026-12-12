import { takeLinkToken } from '../../core/link-token';

/**
 * Run 2 Round A, C-16 (tokens out of URL paths), the helper: a one-time link carries its token in the fragment
 * (/invitation#<org>.<token>, /password-reset#<org>.<token>, /operator/sign-in#setup=<token>); older links carry it in
 * the path (or, for operator setup, the query). takeLinkToken prefers the fragment, then the path, then the query.
 *
 * This file imports a module that does not exist before C-16 is built (red by compile); the page tests are in
 * link-token-pages.spec.ts so they run (red) meanwhile.
 */
describe('C-16 takeLinkToken', () => {
  it('C16_AC1_GivenHashToken_WhenTaken_ThenTokenFromHash', () => {
    expect(takeLinkToken({ hash: '#abc', pathToken: null })).toBe('abc');
    expect(takeLinkToken({ hash: '#0123.tok-_x', pathToken: 'path-tok', queryToken: 'q-tok' })).toBe('0123.tok-_x'); // the fragment wins
  });

  it('C16_AC1_GivenHashWithPrefix_WhenTakenWithPrefix_ThenTokenAfterPrefix', () => {
    expect(takeLinkToken({ hash: '#setup=abc', pathToken: null, prefix: 'setup=' })).toBe('abc');
  });

  it('C16_AC1_GivenNoHash_WhenTaken_ThenPathTokenElseQueryTokenElseNull', () => {
    expect(takeLinkToken({ hash: '', pathToken: 'path-tok' })).toBe('path-tok');
    expect(takeLinkToken({ hash: '', pathToken: null, queryToken: 'q-tok' })).toBe('q-tok');
    expect(takeLinkToken({ hash: '', pathToken: 'path-tok', queryToken: 'q-tok' })).toBe('path-tok');
    expect(takeLinkToken({ hash: '', pathToken: null, queryToken: null })).toBeNull();
    expect(takeLinkToken({ hash: '', pathToken: null })).toBeNull();
  });

  it('C16_AC1_GivenEmptyHash_WhenTaken_ThenNotTreatedAsToken', () => {
    expect(takeLinkToken({ hash: '#', pathToken: null })).toBeNull();
    expect(takeLinkToken({ hash: '#', pathToken: 'path-tok' })).toBe('path-tok');
  });
});
