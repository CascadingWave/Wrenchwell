import { takeLinkToken } from './link-token';

/**
 * Review fix round 1, RF1-03: takeLinkToken decodes the fragment with decodeURIComponent, which throws URIError on a malformed
 * percent sequence ("#abc%"). The page then fails before it cleans the address bar, so the token stays in the address and the
 * history entry. Contract: a malformed fragment gives null (no throw); a well-formed one still decodes.
 */
describe('RF1-03 takeLinkToken with a malformed fragment', () => {
  it('RF1_03_GivenMalformedPercentInFragment_WhenTaken_ThenNullAndNoThrow', () => {
    expect(() => takeLinkToken({ hash: '#abc%', pathToken: null })).not.toThrow();
    expect(takeLinkToken({ hash: '#abc%', pathToken: null })).toBeNull();
    expect(() => takeLinkToken({ hash: '#setup=abc%', pathToken: null, prefix: 'setup=' })).not.toThrow();
    expect(takeLinkToken({ hash: '#setup=abc%', pathToken: null, prefix: 'setup=' })).toBeNull();
    expect(() => takeLinkToken({ hash: '#%E0%A4%A', pathToken: null })).not.toThrow();
  });

  it('RF1_03_GivenWellFormedPercentInFragment_WhenTaken_ThenDecoded', () => {
    expect(takeLinkToken({ hash: '#abc%20d', pathToken: null })).toBe('abc d');
    expect(takeLinkToken({ hash: '#setup=abc%20d', pathToken: null, prefix: 'setup=' })).toBe('abc d');
  });
});
