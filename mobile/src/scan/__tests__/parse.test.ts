// Run 8 R3a MOB-12 scan payloads are untrusted text (QA Engineer, tests first, RED until src/scan/parse exists).
// Contract P2 in src/testing/r3Contract.ts - the pinned label grammars are grounded on DISK (InventoryAdmin.cs P-/B-,
// M029 "WO-" numbering, asset short codes A00042/CWP-01/AST-000142), NOT on the "WW-prefixed" wording of the task
// brief (only BADGES are WWB:-prefixed, BadgeService.cs) - that discrepancy is a QA report finding.
// Red reason today: "not implemented: ../parse arrives in R3 (MOB-12)".
import { load, type ScanModule, type ScanRecord } from '../../testing/r3Contract';

const S = () => load<ScanModule>('../scan/parse', 'MOB-12');

describe('MOB-12 known label formats parse to a kind and code', () => {
  test.each([
    ['A00042', 'asset'],
    ['AST-000142', 'asset'], // the scr-mob-scan mockup's typed sample
    ['CWP-01', 'asset'], // DevSeed / WorkOrderImport sample short codes
    ['P-123456', 'part'],
    ['B-000031', 'location'],
    ['WO-000123', 'work_order'],
  ])('"%s" is a %s label', (raw, kind) => {
    expect(S().parseScanPayload(raw)).toEqual({ kind, code: raw });
  });

  test('normalisation: surrounding whitespace and lower case still match (the server compares upper-cased)', () => {
    expect(S().parseScanPayload('  p-123456 ')).toEqual({ kind: 'part', code: 'P-123456' });
  });
});

describe('MOB-12-AC2 hostile payloads (negative): parsed, never obeyed', () => {
  test.each([
    ['a URL', 'https://evil.example/x'],
    ['a javascript URL', 'javascript:alert(1)'],
    ['a malformed deep link', 'wrenchwell://wo/not-a-uuid'],
    ['5000 characters of junk', 'Z'.repeat(5000)],
    ['an empty payload', ''],
    ['whitespace only', '   '],
  ])('%s answers {kind: unknown} and nothing else', (_what, raw) => {
    const r = S().parseScanPayload(raw);
    expect(r).toEqual({ kind: 'unknown' }); // no code, no URL, nothing executable comes back
  });

  test('the payload is cut at 2048 BEFORE matching: a valid code padded past 2048 with junk still matches', () => {
    // chars 0..2047 are the code plus spaces (normalisation trims them); the junk lives beyond the cap
    const raw = 'P-123456' + ' '.repeat(2040) + 'Z'.repeat(2900);
    expect(S().parseScanPayload(raw)).toEqual({ kind: 'part', code: 'P-123456' });
  });

  test('junk inside the first 2048 characters never matches', () => {
    expect(S().parseScanPayload('P-123456' + 'Z'.repeat(2030))).toEqual({ kind: 'unknown' });
  });
});

describe('MOB-12-AC1/AC4 offline code index', () => {
  const records: ScanRecord[] = [
    { kind: 'asset', code: 'A00042', id: 'a-1' },
    { kind: 'part', code: 'P-123456', id: 'p-1' },
  ];

  test('a downloaded code resolves from the local index without any network call', () => {
    const idx = S().createCodeIndex(records);
    expect(S().resolveOffline('A00042', idx)).toEqual({ kind: 'hit', record: records[0] });
    expect(S().resolveOffline('P-123456', idx)).toEqual({ kind: 'hit', record: records[1] });
  });

  test('codes match case-insensitively (the server compares upper-cased)', () => {
    const idx = S().createCodeIndex(records);
    expect(S().resolveOffline('a00042', idx)).toEqual({ kind: 'hit', record: records[0] });
  });

  test('MOB-12-AC4: a well-formed code not in the index answers not_downloaded and creates nothing', () => {
    const idx = S().createCodeIndex(records);
    expect(S().resolveOffline('A99999', idx)).toEqual({ kind: 'not_downloaded' });
  });
});

describe('R8-36 scan debounce: a repeat of the same code within 1500 ms is ignored', () => {
  test('same code within the window is refused; after the window or a different code is accepted', () => {
    const accept = S().debounceScan();
    expect(accept('A00042', 1000)).toBe(true);
    expect(accept('A00042', 2400)).toBe(false); // 1400 ms later - ignored
    expect(accept('P-123456', 2450)).toBe(true); // a different code is never debounced
    expect(accept('A00042', 4500)).toBe(true); // well past the window however it is anchored
  });
});
