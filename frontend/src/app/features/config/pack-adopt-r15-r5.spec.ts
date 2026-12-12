import * as adopt from './pack-adopt';

/**
 * Run 15 R5 frontend (FDA-03; spec 3.4, D1), written red first. Synthetic data only.
 * CONTRACT (pack-adopt.ts, looked up by name):
 * - changedRows(preview): one row per changedDetail entry of every itemsByKey item: {key, code, oldValue, newValue, oldCitation, newCitation,
 *   oldEffectiveFrom, newEffectiveFrom}; an item without changedDetail (an older server) adds none.
 * - keptKeys(preview): the preview's kept[] (empty when absent).
 */
type Fn = (...args: unknown[]) => unknown;
const h = adopt as unknown as Record<string, Fn | undefined>;

const preview = {
  from: '1.0.0', to: '1.1.0', effectiveFrom: '2027-01-01', noticesToConfirm: [], notYetApplied: [], openRegulatedClocks: [], previewHash: 'h',
  itemsByKey: [
    { key: 'flag_definitions', added: 0, changed: 1, removed: 0, changedDetail: [
      { code: 'food.food_contact_surface', oldValue: '{"label":"A"}', newValue: '{"label":"B"}', oldCitation: 'c1', newCitation: 'c2', oldEffectiveFrom: '2026-11-30', newEffectiveFrom: '2027-01-01' },
    ] },
    { key: 'notices', added: 1, changed: 0, removed: 0 },
  ],
  kept: ['flag_definitions'],
};

describe('Run 15 R5 adopt preview detail (FDA-03)', () => {
  it('FDA03_GivenChangedDetail_ThenOneRowPerChangedItem', () => {
    expect(h['changedRows']!(preview)).toEqual([
      { key: 'flag_definitions', code: 'food.food_contact_surface', oldValue: '{"label":"A"}', newValue: '{"label":"B"}', oldCitation: 'c1', newCitation: 'c2',
        oldEffectiveFrom: '2026-11-30', newEffectiveFrom: '2027-01-01' },
    ]);
  });

  it('FDA03_GivenKept_ThenTheKeptKeys_AndEmptyWhenAbsent', () => {
    expect(h['keptKeys']!(preview)).toEqual(['flag_definitions']);
    expect(h['keptKeys']!({ ...preview, kept: undefined })).toEqual([]);
  });
});
