import { PROJECT_CHIP, projectPicks, projectsForCreate } from './wo-project-pick';
import { listParams, viewState } from './models-r7a';

/**
 * Run 4 Gate 4 cheap gap (frontend half; fix builder, new spec file): the work order list Project filter and the Add work order
 * Project field. GET /projects answers an array or { items }; the filter sends ?projectId=; the add form offers Draft or Active
 * projects at the chosen location's site only (the server still decides).
 */
describe('Gate 4 cheap gap: project filter and project field', () => {
  const body = {
    items: [
      { id: 'p2', code: 'PRJ-0002', name: 'Boiler house', state: 'on_hold', siteIds: ['s1'] },
      { id: 'p1', code: 'PRJ-0001', name: 'Annual shutdown', state: 'active', siteIds: ['s1', 's2'] },
      { id: 'p3', code: 'PRJ-0003', name: 'Depot roof', state: 'draft', siteIds: ['s2'] },
      { id: 'p4', code: 'PRJ-0004', name: 'Closed one', state: 'closed', siteIds: ['s1'] },
    ],
  };

  it('reads the project list as CODE Name choices in label order', () => {
    const picks = projectPicks(body);
    expect(picks.map((p) => p.label)).toEqual(['PRJ-0001 Annual shutdown', 'PRJ-0002 Boiler house', 'PRJ-0003 Depot roof', 'PRJ-0004 Closed one']);
    expect(projectPicks(body.items).length).toBe(4);
    expect(projectPicks(null)).toEqual([]);
    expect(PROJECT_CHIP).toContain('{value}');
  });

  it('offers only Draft or Active projects of the site on the add form', () => {
    const picks = projectPicks(body);
    expect(projectsForCreate(picks, 's1').map((p) => p.id)).toEqual(['p1']);
    expect(projectsForCreate(picks, 's2').map((p) => p.id)).toEqual(['p1', 'p3']);
    expect(projectsForCreate(picks, null).map((p) => p.id)).toEqual(['p1', 'p3']);
  });

  it('sends and restores the projectId filter of the list', () => {
    expect(listParams({ projectId: 'p1', q: 'pump' })).toEqual(expect.objectContaining({ projectId: 'p1', q: 'pump' }));
    expect(listParams({ projectId: '  ' })['projectId']).toBeUndefined();
    expect(viewState({ projectId: 'p1' }).projectId).toBe('p1');
  });
});
