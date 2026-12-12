import { headerCells, mapHeaders, normalizeHeader } from './header-map';

// Run 6 R4b (Developer, PLT-54 A10): the browser-side header mapping of the onboarding screen (pure, nothing uploaded).
describe('header-map (PLT-54 browser-side header mapping)', () => {
  it('normalizes case, spaces, hyphens, dots and a byte order mark', () => {
    expect(normalizeHeader('  Location Code ')).toBe('location_code');
    expect(normalizeHeader('﻿parent-code')).toBe('parent_code');
    expect(normalizeHeader('Time.Zone')).toBe('time_zone');
    expect(normalizeHeader('   ')).toBe('');
  });

  it('reads the first line only, with quoted cells and escaped quotes', () => {
    expect(headerCells('location_code,"name, full","say ""hi"""\r\nA,B,C')).toEqual(['location_code', 'name, full', 'say "hi"']);
    expect(headerCells('')).toEqual([]);
    expect(headerCells('a,,b\n')).toEqual(['a', '', 'b']);
  });

  it('maps every template column, lists the missing required columns and the unused headers', () => {
    const m = mapHeaders(['Location code', 'NAME', 'Colour'], ['location_code', 'name', 'site'], ['parent_code']);
    expect(m.columns).toEqual([
      { column: 'location_code', required: true, header: 'Location code' },
      { column: 'name', required: true, header: 'NAME' },
      { column: 'site', required: true, header: null },
      { column: 'parent_code', required: false, header: null },
    ]);
    expect(m.missing).toEqual(['site']);
    expect(m.unknown).toEqual(['Colour']);
    expect(m.duplicates).toEqual([]);
  });

  it('reports a header given twice once as a duplicate and never maps an empty header', () => {
    const m = mapHeaders(['code', 'Code', '', 'name'], ['code', 'name']);
    expect(m.duplicates).toEqual(['Code']);
    expect(m.missing).toEqual([]);
    expect(m.unknown).toEqual([]);
  });

  it('a missing optional column is not missing', () => {
    expect(mapHeaders(['code', 'name'], ['code', 'name'], ['notes']).missing).toEqual([]);
  });
});
