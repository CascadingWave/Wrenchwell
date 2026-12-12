import { describe, expect, it } from 'vitest';
import { peopleOf } from './pack-models';

/** Run 14 R6 delta FXR6-5 (REF-59 spec line 52, F1464): the people answer omits the badge where no certification pack is on; peopleOf keeps it optional. */
describe('peopleOf (Run 14 FXR6-5)', () => {
  it('keeps the badge when the answer carries one', () => {
    const p = peopleOf({ items: [{ id: 'u1', name: 'Dana Wu', certification: { state: 'certified', types: ['Refrigerant technician Type II'] } }] });
    expect(p).toEqual([{ id: 'u1', name: 'Dana Wu', certification: { state: 'certified', types: ['Refrigerant technician Type II'] } }]);
  });

  it('adds no certification key when the answer has none (id and name only, the Run 12 D3 shape)', () => {
    const p = peopleOf({ items: [{ id: 'u2', name: 'Lee Park' }] });
    expect(p).toEqual([{ id: 'u2', name: 'Lee Park' }]);
    expect(Object.keys(p[0])).toEqual(['id', 'name']);
  });
});
