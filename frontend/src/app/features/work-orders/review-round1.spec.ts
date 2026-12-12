import { w6b } from '../../core/strings/work-orders-r6b';
import { addendumLine } from './models-r6b';

/**
 * Review fix round 1 (orchestrator, 2026-11-04), F166, red first (Developer). Contract:
 * Runs/Run3/work/dev_scratch/briefs/G4_review_round1_contract.md. When the server hides an addendum's values (valuesHidden, CSE-11),
 * the line shows the hidden-values sentence AND the addendum's body, which the server still sends; never the values.
 */
describe('F166 addendum line with hidden values keeps the body', () => {
  const base = {
    seq: 3, reason: 'Estimate keyed wrong', fieldName: 'estimatedCost', oldValue: null, newValue: null, createdByName: 'Ada Admin', // as the server sends them
    recordedAt: '2026-11-03T10:00:00Z', valuesHidden: true,
  };

  it('shows the hidden-values sentence and the body', () => {
    const line = addendumLine({ ...base, body: 'Supplier quote attached to the order file' });
    expect(line).toContain(w6b.line.hidden);
    expect(line).toContain('Supplier quote attached to the order file');
  });

  it('shows only the hidden-values sentence when there is no body', () => {
    const line = addendumLine({ ...base, body: null });
    expect(line).toContain(w6b.line.hidden);
    expect(line).not.toMatch(/undefined|null/);
  });
});
