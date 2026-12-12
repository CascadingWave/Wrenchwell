import { grantWarningText, teamGrantWarnings } from './rr-models-r4';

/**
 * Run 17 R2 (FX17-18, OR66): a team grant or team join answer to a person without the qualifications view carries a generic warning entry
 * with no code (null or absent) but a typeName ("Training check needed"). That entry is kept by teamGrantWarnings, and grantWarningText shows
 * the typeName alone (no code, no training state). Entries with neither a code nor a typeName are still dropped. Fixtures are synthetic.
 */
describe('Run 17 R2 FX17-18 OR66 team grant warnings: the generic code-free answer', () => {
  it('FX17_18_GivenAnEntryWithNullCodeAndATypeName_WhenRead_ThenItIsKept', () => {
    const r = teamGrantWarnings({ warnings: [{ userId: 'u1', name: 'Pat Planner', code: null, typeName: 'Training check needed' }] });
    expect(r.items.length).toBe(1);
    expect(r.items[0]).toEqual(expect.objectContaining({ userId: 'u1', name: 'Pat Planner', code: '', typeName: 'Training check needed' }));
    expect(r.more).toBe(0);
  });

  it('FX17_18_GivenAnEntryWithNoCodeKeyAndASnakeCaseTypeName_WhenRead_ThenItIsKept', () => {
    const r = teamGrantWarnings({ warnings: [{ user_id: 'u2', name: 'Lee Lead', type_name: 'Training check needed' }] });
    expect(r.items.map((w) => [w.userId, w.typeName])).toEqual([['u2', 'Training check needed']]);
  });

  it('FX17_18_GivenTheGenericEntry_WhenTextIsMade_ThenOnlyTheTypeNameIsShownWithNoCode', () => {
    const [w] = teamGrantWarnings({ warnings: [{ userId: 'u1', name: 'Pat Planner', code: null, typeName: 'Training check needed' }] }).items;
    const t = grantWarningText(w);
    expect(t).toBe('Training check needed');
    expect(t).not.toMatch(/code|\(\s*\)|:\s*$/i);
  });

  it('FX17_18_GivenEntriesWithNeitherCodeNorTypeName_WhenRead_ThenTheyAreStillDropped', () => {
    const r = teamGrantWarnings({ warnings: [
      { userId: 'u3', name: 'No Data', code: null, typeName: null },
      { userId: 'u4', name: 'Empty', code: '', typeName: '' },
      { userId: 'u5', name: 'Absent' },
      { userId: 'u1', name: 'Pat Planner', typeName: 'Training check needed' },
    ] });
    expect(r.items.map((w) => w.userId)).toEqual(['u1']);
  });

  it('FX17_18_GivenACodedEntryBesideTheGenericOne_WhenRead_ThenBothKeptAndTheCodedTextIsUnchanged', () => {
    const r = teamGrantWarnings({ warnings: [
      { userId: 'u6', name: 'Sam Signer', code: 'ers_training_missing', typeName: 'Electronic records and signature training' },
      { userId: 'u1', name: 'Pat Planner', code: null, typeName: 'Training check needed' },
    ] });
    expect(r.items.map(grantWarningText)).toEqual(['Electronic records and signature training: none recorded.', 'Training check needed']);
  });
});
